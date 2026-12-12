package main

import (
	"context"
	"crypto/tls"
	"encoding/json"
	"io"
	"log"
	"net"
	"os"
	"strings"
	"time"

	"tailscale.com/client/local"
	"tailscale.com/tsnet"
)

// Only the authenticated web enrollment handler can set allowed-node.
func forward(lc *local.Client, cert tls.Certificate, conn net.Conn) {
	defer conn.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 4*time.Second)
	defer cancel()
	id, err := lc.WhoIs(ctx, conn.RemoteAddr().String())
	allowed, readErr := os.ReadFile("allowed-node")
	if err != nil || readErr != nil || id.Node == nil || id.Node.StableID == "" || string(id.Node.StableID) != strings.TrimSpace(string(allowed)) {
		return
	}
	client := tls.Server(conn, &tls.Config{Certificates: []tls.Certificate{cert}, MinVersion: tls.VersionTLS12})
	if err := client.HandshakeContext(ctx); err != nil {
		return
	}
	gate, err := net.DialTimeout("tcp4", "127.0.0.1:25565", 4*time.Second)
	if err != nil {
		return
	}
	defer gate.Close()
	done := make(chan struct{}, 1)
	go func() { io.Copy(gate, client); done <- struct{}{} }()
	go func() { io.Copy(client, gate); done <- struct{}{} }()
	<-done
}

func main() {
	cert, err := tls.LoadX509KeyPair("tls.crt", "tls.key")
	if err != nil { log.Fatal(err) }
	s := &tsnet.Server{Hostname: "mc-relay", Dir: "state", UserLogf: func(string, ...any) {}}
	defer s.Close()
	lc, err := s.LocalClient()
	if err != nil { log.Fatal(err) }
	go func() {
		var last string
		for {
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			st, err := lc.StatusWithoutPeers(ctx)
			cancel()
			if err == nil {
				ip := ""
				if st.BackendState == "Running" {
					for _, addr := range st.TailscaleIPs { if addr.Is4() { ip = addr.String(); break } }
				}
				b, _ := json.Marshal(map[string]string{"state": st.BackendState, "ip": ip, "login": st.AuthURL})
				if string(b) != last && os.WriteFile("status.tmp", b, 0600) == nil && os.Rename("status.tmp","status.json") == nil { last = string(b) }
			}
			time.Sleep(2*time.Second)
		}
	}()
	if _, err := s.Up(context.Background()); err != nil { log.Fatal(err) }
	ln, err := s.Listen("tcp4", ":25565")
	if err != nil { log.Fatal(err) }
	defer ln.Close()
	for {
		conn, err := ln.Accept()
		if err != nil { log.Fatal(err) }
		go forward(lc, cert, conn)
	}
}
