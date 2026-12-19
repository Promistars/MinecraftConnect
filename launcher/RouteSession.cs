using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

partial class MinecraftConnect
{
    sealed class Channel : IDisposable
    {
        public readonly ProbeWire Wire;
        IDisposable transport;

        public Channel(ProbeWire wire, IDisposable transport)
        {
            Wire = wire;
            this.transport = transport;
        }

        public void Dispose()
        {
            var current = Interlocked.Exchange(ref transport, null);
            if (current == null) return;
            if (Wire.Socket != null) Wire.Socket.Abort();
            current.Dispose();
        }
    }

    static async Task<Channel> OpenChannel(Route route)
    {
        if (route == campus)
        {
            var link = await Campus();
            if (link == null) return null;
            return new Channel(new ProbeWire { Input = link.Input, Stream = link.Output }, link);
        }
        if (route != cloud)
        {
            var link = await FrpConnection.Open(route, token);
            if (link == null) return null;
            return new Channel(new ProbeWire { Stream = link.Stream }, link);
        }

        var socket = new ClientWebSocket();
        try
        {
            using (var timeout = new CancellationTokenSource(8000))
                if (!await Authenticate(socket, "OPEN " + token, timeout.Token))
                    throw new UnauthorizedAccessException("设备凭证已失效。");
            return new Channel(new ProbeWire { Socket = socket }, socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    static async Task VerifyEntry()
    {
        // Verification doesn't select or pin the path used by the game.
        foreach (var route in routes)
        {
            if (!RoutePolicy.Allowed(route)) continue;
            try
            {
                using (var channel = await OpenChannel(route))
                    if (channel != null) return;
            }
            catch (UnauthorizedAccessException) { throw; }
            catch (Exception) { }
        }
        throw new IOException("各条线路均未完成验证，请检查网络后重试。");
    }

    sealed class RouteSession
    {
        // ZR1 header is type + little-endian frame number + unsigned payload length.
        const int Block = 32768, Window = 128;
        static byte[] Frame(char kind, int number, byte[] data = null, int count = 0)
        {
            byte[] frame = new byte[count + 7];
            frame[0] = (byte)kind;
            Buffer.BlockCopy(BitConverter.GetBytes(number), 0, frame, 1, 4);
            frame[5] = (byte)count;
            frame[6] = (byte)(count >> 8);
            if (count > 0) Buffer.BlockCopy(data, 0, frame, 7, count);
            return frame;
        }

        sealed class PathLink
        {
            public readonly Route Route;
            public readonly SemaphoreSlim Work = new SemaphoreSlim(0);
            public Channel Channel;
            public Task Lifetime;
            public readonly TaskCompletionSource<bool> Retire = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public bool Closed, Ready;
            public long Started, NextPing, NextHedge;
            public int Ping, LastAck, Cursor, Generation, Slow, Samples, Mirrored;
            public double Latest, Average, Jitter;

            public PathLink(Route route, long now) { Route = route; Started = now; }
            public void Wake() { if (Work.CurrentCount == 0) Work.Release(); }
            public void Record(long now)
            {
                double ms = Math.Max(1, now - Ping);
                Jitter = Samples == 0 ? 0 : Jitter * .65 + Math.Abs(ms - Latest) * .35;
                Average = Samples == 0 ? ms : Average * .45 + ms * .55;
                Latest = ms;
                Slow = ms > 150 ? Slow + 1 : 0;
                Samples++;
                Ping = 0;
            }
            public double Delay(long now)
            {
                return Math.Max(Latest, Ping == 0 ? 0 : now - Ping);
            }
            public double Score(long now)
            {
                return Math.Max(Average + .4 * Jitter, Delay(now));
            }
            public string Status(long now)
            {
                return Route.Name + " " + Delay(now).ToString("F0") + " ms";
            }
        }

        readonly NetworkStream game;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly object sync = new object();
        readonly Dictionary<Route, PathLink> paths = new Dictionary<Route, PathLink>();
        // Keep the cost of a stall even if the path is closed and re-probed.
        readonly Dictionary<Route, long> unstableUntil = new Dictionary<Route, long>();
        readonly Dictionary<int, byte[]> pending = new Dictionary<int, byte[]>();
        readonly SemaphoreSlim window = new SemaphoreSlim(Window);
        readonly SemaphoreSlim deliver = new SemaphoreSlim(1, 1);
        readonly TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly byte[] hello = new byte[20];
        readonly Func<Route,Task<Channel>> connect;
        readonly RouteHistory history;
        readonly DownloadCodec codec = new DownloadCodec();
        readonly Dictionary<Route,long[]> usage = new Dictionary<Route,long[]>();
        long nextMeter=10000;
        void Count(Route route,int up,int down,int reused=0,int compressed=0)
        {
            if (history==null) return;
            lock(sync)
            {
                long[] totals;
                if(!usage.TryGetValue(route,out totals))usage[route]=totals=new long[4];
                totals[0]+=up;
                totals[1]+=down;
                totals[2]+=reused;
                totals[3]+=compressed;
            }
        }
        void Meter(long now)
        {
            foreach(var x in usage)
                history.Add(now,"bytes",x.Key.Name,x.Value[0],x.Value[1],x.Value[2],x.Value[3]);
            usage.Clear();
            nextMeter=now+10000;
        }
        long nextSnapshot, lastLoop, worstLoop, worstAck, lastDownload;
        byte[] instance;
        PathLink main, spare, reserve;
        int sent, acked, received, generation;
        long switched, nextScan, nextUrgent, nextDisplay, lastProgress, firstReady, outage;
        long budgetStart;
        int mirroredBytes;
        bool stopping;

        public RouteSession(TcpClient client, Func<Route,Task<Channel>> open = null)
        {
            game = client.GetStream();
            connect = open ?? OpenChannel;
            if (!String.IsNullOrEmpty(token)) history = new RouteHistory(clock);
            hello[1] = (byte)'Z';
            hello[2] = (byte)'R';
            hello[3] = (byte)'1';
            Buffer.BlockCopy(Guid.NewGuid().ToByteArray(), 0, hello, 4, 16);
        }

        async Task Upload()
        {
            byte[] data = new byte[Block];
            try
            {
                while (true)
                {
                    await window.WaitAsync();
                    int n = await game.ReadAsync(data, 0, Block);
                    if (n == 0) break;
                    lock (sync)
                    {
                        if (stopping) return;
                        if (sent == acked) lastProgress = clock.ElapsedMilliseconds;
                        sent++;
                        pending.Add(sent, Frame('D', sent, data, n));
                        if (main != null) main.Wake();
                        if (spare != null) spare.Wake();
                    }
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            finally { done.TrySetResult(true); }
        }

        async Task Receive(PathLink link)
        {
            ProbeWire wire = link.Channel.Wire;
            await wire.Send(hello);
            byte[] header = await wire.Read(7);
            if (header[0] != 'H' || BitConverter.ToUInt16(header, 5) != 16)
                throw new IOException("网关版本不兼容。");
            byte[] id = await wire.Read(16);
            Count(link.Route,hello.Length,header.Length+id.Length);
            bool encoded=BitConverter.ToInt32(header,1)==2;
            if (encoded)
            {
                byte[] caps=Frame('V',NativeZstd.Available ? 2 : 1);
                await wire.Send(caps);
                Count(link.Route,caps.Length,0);
            }
            lock (sync)
            {
                if (link.Closed) return;
                if (instance == null) instance = id;
                // Never replay login or gameplay into another gateway instance.
                if (!instance.SequenceEqual(id)) return;
                link.Ready = true;
                link.Wake();
            }
            while (true)
            {
                header = await wire.Read(7);
                Count(link.Route,0,header.Length);
                int number = BitConverter.ToInt32(header, 1);
                int size = BitConverter.ToUInt16(header, 5);
                char kind = (char)header[0];
                if ((kind=='D' || kind=='R' || kind=='Z') && size > 0 && size <= Block)
                {
                    byte[] bytes = await wire.Read(size);
                    // All copies consume traffic. Credit only the first ordered delivery.
                    int wireSize=bytes.Length;
                    bool accounted=false;
                    await deliver.WaitAsync();
                    try
                    {
                        lock (sync)
                        {
                            if (stopping) return;
                            if (number != received + 1) continue;
                        }
                        if(encoded) bytes=codec.Decode(kind,bytes);
                        else if(kind!='D') throw new InvalidDataException();
                        await game.WriteAsync(bytes, 0, bytes.Length);
                        lock (sync)
                        {
                            int saved=Math.Max(0,bytes.Length-wireSize);
                            Count(link.Route,0,wireSize,kind=='R'?saved:0,kind=='Z'?saved:0);
                            accounted=true;
                            received = number;
                            lastDownload = clock.ElapsedMilliseconds;
                            if (main != null) main.Wake();
                        }
                    }
                    finally
                    {
                        if(!accounted) Count(link.Route,0,wireSize);
                        deliver.Release();
                    }
                    continue;
                }
                if (size != 0) return;
                lock (sync)
                {
                    if (link.Closed) return;
                    if (kind == 'P' && number == link.Ping)
                    {
                        long now = clock.ElapsedMilliseconds;
                        link.Record(now);
                        if (history != null) history.Add(now, "ping", link.Route.Name, (int)link.Latest);
                        if (link.Latest >= 200 || link.Slow >= 2) Penalize(link, now);
                    }
                    else if (kind == 'A' && number <= sent)
                    {
                        if (number > acked) lastProgress = clock.ElapsedMilliseconds;
                        while (acked < number)
                        {
                            pending.Remove(++acked);
                            window.Release();
                        }
                    }
                    else if (kind == 'E' && number == received)
                    {
                        done.TrySetResult(true);
                        return;
                    }
                    else return;
                }
            }
        }

        // Exactly one writer per transport, including during failover.
        bool Healthy(long now)
        {
            return main!=null && !main.Closed && main.Delay(now)<140 && main.Slow==0
                && !(acked<sent && now-lastProgress>=120);
        }

        byte[] Next(PathLink link)
        {
            if (!link.Ready) return null;
            long now = clock.ElapsedMilliseconds;
            if (main == link && link.Generation != generation)
            {
                link.Generation = generation;
                link.Cursor = acked;
                link.LastAck = 0;
                return Frame('S', generation);
            }
            if (link.Ping == 0 && now >= link.NextPing)
            {
                bool stable=Healthy(now) && link.Samples>=5 && now-switched>=3000;
                link.NextPing = now + (stable ? (link==main ? 450 : link==spare ? 800 : 1200) : 250);
                link.Ping = (int)Math.Max(1, now);
                return Frame('P', link.Ping);
            }
            if (main == link)
            {
                if (link.LastAck != received)
                {
                    link.LastAck = received;
                    return Frame('A', received);
                }
                link.Cursor = Math.Max(link.Cursor, acked);
                if (link.Cursor < sent) return pending[++link.Cursor];
            }
            else if (spare == link)
            {
                if (Healthy(now))
                {
                    // Keep a sparse rescue request for a downstream-only stall.
                    if(now<link.NextHedge)return null;
                    link.NextHedge=now+1000;
                    return Frame('B',0);
                }
                if (RoutePolicy.Save(link.Route) && main!=null && !main.Closed &&
                    main.Delay(now)<150 && !(acked<sent && now-lastProgress>=150)) return null;
                if (now >= budgetStart + 1000)
                {
                    mirroredBytes = 0;
                    budgetStart = now;
                }
                if (now >= link.NextHedge)
                {
                    link.NextHedge = now + 125;
                    return Frame('B', 0);
                }
                // Only duplicate a contiguous prefix. The gate accepts the first
                // copy of each frame and has no out-of-order buffer.
                link.Mirrored = Math.Max(link.Mirrored, acked);
                if (link.Mirrored < sent)
                {
                    byte[] copy = pending[link.Mirrored + 1];
                    if (copy.Length <= 2048 && mirroredBytes + copy.Length <= 8192)
                    {
                        link.Mirrored++;
                        mirroredBytes += copy.Length;
                        return copy;
                    }
                }
            }
            return null;
        }

        async Task Send(PathLink link)
        {
            while (true)
            {
                byte[] packet;
                lock (sync)
                {
                    if (link.Closed && (!stopping || !link.Ready)) return;
                    packet = link.Closed ? Frame('X', 0) : Next(link);
                }
                if (packet == null) await link.Work.WaitAsync();
                else
                {
                    await link.Channel.Wire.Send(packet);
                    Count(link.Route,packet.Length,0);
                    if (packet[0] == 'X') return;
                }
            }
        }
        void Penalize(PathLink link, long now)
        {
            unstableUntil[link.Route] = now + 30000;
        }

        double Cost(PathLink link, long now)
        {
            long until;
            unstableUntil.TryGetValue(link.Route, out until);
            double penalty = Math.Max(0, until - now) / 200.0;
            // Do not let an estimated budget prevent rescue of a stalled link.
            bool emergency = main!=null && !main.Closed && (main.Delay(now)>=200 ||
                main.Slow>=2 || (acked<sent && now-lastProgress>=200));
            return link.Score(now) + penalty + (emergency ? 0 : RoutePolicy.Penalty(link.Route));
        }

        void Drop(PathLink link, string reason = "closed")
        {
            if (link.Closed) return;
            link.Closed = true;
            link.Retire.TrySetResult(true);
            paths.Remove(link.Route);
            if (!stopping && history != null && reason != "retired")
            {
                long now = clock.ElapsedMilliseconds;
                history.Add(now, "down", link.Route.Name,
                    reason == "closed" && link.Samples == 0 ? "unavailable" : reason,
                    now - (link.Ping == 0 ? link.Started : link.Ping));
            }
            link.Wake();
            if (!stopping && (main == link || spare == link || reserve == link))
            {
                Penalize(link, clock.ElapsedMilliseconds);
                nextScan = 0;
            }
        }

        async Task Maintain(PathLink link)
        {
            try
            {
                using (var channel = await connect(link.Route))
                {
                    lock (sync)
                    {
                        if (channel == null || link.Closed) return;
                        link.Channel = channel;
                    }
                    Task input = Receive(link);
                    Task output = Send(link);
                    await Task.WhenAny(input, output, link.Retire.Task);
                    lock (sync) Drop(link);
                    if (stopping && link.Ready)
                        await Task.WhenAny(output, Task.Delay(300));
                    channel.Dispose();
                    await Task.WhenAll(input, output);
                }
            }
            catch (UnauthorizedAccessException e) { done.TrySetException(e); }
            catch (Exception) { /* The supervisor retires an unavailable path. */ }
            finally { lock (sync) Drop(link); }
        }

        static string Label(PathLink link)
        {
            return link == null || link.Closed ? "" : link.Route.Name;
        }

        void Select(PathLink link, long now, string reason)
        {
            if (history != null)
                history.Add(now, "switch", main == null ? "" : main.Route.Name, link.Route.Name,
                    reason, main == null ? 0 : (int)main.Delay(now), (int)link.Delay(now));
            main = link;
            // Before initial selection there was no upstream able to acknowledge
            // login data. Don't count that probe window as a stalled connection.
            if (generation==0) lastProgress=now;
            generation++;
            switched = now;
            outage = 0;
            main.Wake();
            nextDisplay = now;
        }

        void Update(long now)
        {
            foreach (PathLink link in paths.Values.ToArray())
            {
                if (!RoutePolicy.Allowed(link.Route) && link!=main)
                {
                    Drop(link,"retired");
                    continue;
                }
                if ((!link.Ready && now - link.Started > 10500) ||
                    (link.Ping != 0 && now - link.Ping > 5000))
                    Drop(link, "timeout");
                else if (link.Ready && ((link.Ping == 0 && now >= link.NextPing)
                    || (link == spare && now >= link.NextHedge))) link.Wake();
            }

            bool lost = main == null || main.Closed;
            bool blocked = acked < sent && now - lastProgress >= 200;
            bool stalled = !lost && (main.Delay(now) >= 200 || main.Slow >= 2 || blocked);
            if (stalled && now - switched >= 200) Penalize(main, now);
            var ranked = paths.Values.Where(x => x.Samples > 0 && RoutePolicy.Allowed(x.Route))
                .OrderBy(x => Cost(x, now)).ToArray();
            PathLink best = ranked.FirstOrDefault();
            if (lost)
            {
                if (outage == 0) outage = Math.Max(1, now);
                if (now - outage > (generation == 0 ? 15000 : 11000))
                    done.TrySetException(new IOException("所有线路均未恢复，请在多人游戏列表重新加入。"));
                if (best != null)
                {
                    if (firstReady == 0) firstReady = now;
                    if (generation > 0 || now - firstReady >= 250)
                        Select(best, now, generation == 0 ? "initial" : "lost");
                }
            }
            else if (best != null && best != main)
            {
                double score = Cost(main, now);
                bool better = Cost(best, now) + Math.Max(20, score * .20) < score;
                bool stable = now - switched >= 15000 && best.Samples >= 5;
                bool rescue = stalled && now - switched >= 200 &&
                    (best.Delay(now) < 150 || best.Delay(now) + 80 < main.Delay(now));
                if (!RoutePolicy.Allowed(main.Route))
                {
                    var previous=main;
                    Select(best,now,"quota");
                    Drop(previous,"retired");
                }
                else if (better && (rescue || stable || (generation == 1 && now < 2500)))
                    Select(best, now, rescue ? (blocked ? "ack" : "slow") : "better");
            }
            var replacement = ranked.Where(x => x != main)
                .OrderBy(x=>Cost(x,now)+(main!=null && main.Route.Address!=null && x.Route.Address!=null?20:0))
                .FirstOrDefault();
            if (spare != replacement)
            {
                spare = replacement;
                if (spare != null)
                {
                    spare.Mirrored = acked;
                    spare.Wake();
                }
            }
            var third = ranked.FirstOrDefault(x => x != main && x != spare);
            if (reserve == null && third != null) nextDisplay = Math.Min(nextDisplay, now + 500);
            reserve = third;
            if (main != null && !main.Closed && now >= nextDisplay)
            {
                string status = String.Format("主线 {0} · 热备 {1} · 第三线 {2}{3}", main.Status(now),
                    spare == null ? "测速中" : spare.Status(now),
                    reserve == null ? "测速中" : reserve.Status(now),
                    generation > 1 ? " · 已切换 " + (generation - 1) + " 次" : "");
#if STANDALONE
                NetworkStatus = status;
#else
                Task.Run(() => Console.WriteLine(status));
#endif
                nextDisplay = now + 15000;
            }

            // Probe all alternatives immediately on trouble, even if the spare is also slow.
            bool urgent = (stalled || (lost && generation > 0) ||
                (main != null && spare == null)) && now >= nextUrgent;
            if (now >= nextScan || urgent)
            {
                nextScan = now + (Healthy(now) && spare!=null && reserve!=null ? 45000 : 15000);
                nextUrgent = now + 3000;
                foreach (var route in routes)
                {
                    if (paths.ContainsKey(route) || !RoutePolicy.Allowed(route)) continue;
                    var link = new PathLink(route, now);
                    paths.Add(route, link);
                    link.Lifetime = Task.Run(() => Maintain(link));
                }
            }
            foreach (var link in ranked)
                if (link != main && link != spare && link != reserve && link.Samples >= 3 && now - link.Started >= 2000)
                    Drop(link, "retired");

            if (history == null) return;
            worstLoop = Math.Max(worstLoop, now - lastLoop);
            lastLoop = now;
            if (acked < sent) worstAck = Math.Max(worstAck, now - lastProgress);
            if (now >= nextSnapshot)
            {
                history.Add(now, "state", Label(main), Label(spare), Label(reserve),
                    worstAck, sent - acked, now - lastDownload, worstLoop);
                nextSnapshot = now + 1000;
                worstLoop = worstAck = 0;
                if (now>=nextMeter) Meter(now);
                history.Flush(now, false);
            }
        }

        public async Task Run()
        {
            Task upload = Upload();
            Task closing;
            try
            {
                while (!done.Task.IsCompleted)
                {
                    lock (sync) Update(clock.ElapsedMilliseconds);
                    await Task.WhenAny(done.Task, Task.Delay(25));
                }
                await done.Task;
            }
            finally
            {
                lock (sync)
                {
                    stopping = true;
                    if (history != null)
                    {
                        long now = clock.ElapsedMilliseconds;
                        Meter(now);
                        history.Add(now, "end", done.Task.IsFaulted ? "failed" : "closed");
                        history.Flush(now, true);
                    }
                    closing = Task.WhenAll(paths.Values.Where(x => x.Ready).Select(x => x.Lifetime));
                    foreach (var link in paths.Values.ToArray()) Drop(link);
                }
                game.Close();
                window.Release();
            }
            // Give the clean disconnect frame time to leave before a short-lived host exits.
            await Task.WhenAny(closing, Task.Delay(500));
            await upload;
        }
    }
}
