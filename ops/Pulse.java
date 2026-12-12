package xyz.friendsmc.pulse;

import com.google.gson.*;
import java.nio.file.*;
import java.nio.charset.StandardCharsets;
import java.lang.management.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.*;
import net.fabricmc.api.DedicatedServerModInitializer;
import net.fabricmc.fabric.api.event.lifecycle.v1.*;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.players.*;
import net.minecraft.server.permissions.*;

public final class Pulse implements DedicatedServerModInitializer {
    private static final Path dir=Path.of("friendsmc-state");
    private final ScheduledExecutorService io=Executors.newSingleThreadScheduledExecutor(r->{
        Thread t=new Thread(r,"FriendsMC-metrics");t.setDaemon(true);return t;
    });
    private static final AtomicLong chunkTotal=new AtomicLong(),reads=new AtomicLong(),max=new AtomicLong();
    private final AtomicBoolean pending=new AtomicBoolean();
    private long last;
    private int ticks;
    public static void sampled(long ns) {
        chunkTotal.addAndGet(ns); reads.incrementAndGet();max.accumulateAndGet(ns,Math::max);
    }
    public void onInitializeServer(){
        ServerLifecycleEvents.SERVER_STARTED.register(s->{
            last=System.nanoTime(); ticks=s.getTickCount();
            io.scheduleWithFixedDelay(()->poll(s),1,5,TimeUnit.SECONDS);
        });
        ServerLifecycleEvents.SERVER_STOPPING.register(_->io.shutdown());
    }
    private void poll(MinecraftServer server) {
        if(!pending.compareAndSet(false,true))return;
        try{
            Files.createDirectories(dir);
            Path request=dir.resolve("roles.pending");
            String msg=Files.isRegularFile(request,LinkOption.NOFOLLOW_LINKS) && Files.size(request)<128 ?
                    Files.readString(request).strip() : "";
            if(!msg.isEmpty())Files.delete(request);
            server.execute(()->{
                try{
                    String outcome="";
                    if(!msg.isEmpty()){
                        try {outcome=apply(server,msg);}
                        catch(Exception e){outcome="failed";System.err.println("[FriendsMC] permission update rejected");}
                    }
                    var record=measure(server);final String reply=outcome;
                    if(!io.isShutdown())io.execute(()->{
                        try{
                            write("pulse.json",record.toString());
                            if(!reply.isEmpty())write("roles.result",reply);
                        }catch(Exception e){System.err.println("[FriendsMC] metrics write failed");}
                    });
                }finally{pending.set(false);}
            });
        }catch(Exception e){pending.set(false);System.err.println("[FriendsMC] metrics unavailable");}
    }
    private static void write(String name,String text) throws Exception{
        Path tmp=Files.createTempFile(dir,".pulse-",".tmp");
        Files.writeString(tmp,text);
        Files.move(tmp,dir.resolve(name),StandardCopyOption.ATOMIC_MOVE,StandardCopyOption.REPLACE_EXISTING);
    }
    // No console command input. Only a known, non-owner offline identity may be changed.
    private static String apply(MinecraftServer s,String msg){
        if(!msg.matches("[a-f0-9]{16} [a-zA-Z0-9_]{3,16} (allow|deny|level[0-3])"))return "invalid";
        String[] a=msg.split(" ");
        String owner=System.getenv("FRIENDSMC_OWNER");
        if(owner==null || !owner.matches("[a-zA-Z0-9_]{3,16}") || a[1].equalsIgnoreCase(owner))return "protected";
        NameAndId id=new NameAndId(UUID.nameUUIDFromBytes(("OfflinePlayer:"+a[1]).getBytes(StandardCharsets.UTF_8)),a[1]);
        PlayerList pl=s.getPlayerList();
        if(a[2].equals("allow"))pl.getWhiteList().add(new UserWhiteListEntry(id));
        else if(a[2].equals("deny")){
            if(pl.isOp(id))return "operator";
            pl.getWhiteList().remove(id);
        }else{
            int level=a[2].charAt(5)-'0';
            if(level==0)pl.deop(id);
            else if(pl.isWhiteListed(id))
                pl.op(id,Optional.of(LevelBasedPermissionSet.forLevel(PermissionLevel.byId(level))),Optional.of(false));
            else return "not listed";
        }
        return a[0]+" ok";
    }
    private JsonObject measure(MinecraftServer server){
        JsonObject o=new JsonObject();
        long now=System.nanoTime();int n=server.getTickCount();
        o.addProperty("at",System.currentTimeMillis()/1000);
        o.addProperty("tps",Math.min(20d,1e9*(n-ticks)/Math.max(1,now-last)));
        o.addProperty("paused",server.isPaused() || n==ticks);
        o.addProperty("mspt",server.getAverageTickTimeNanos()/1e6);
        long[] samples=server.getTickTimesNanos().clone();
        Arrays.sort(samples);
        o.addProperty("p95",samples[(samples.length-1)*95/100]/1e6);
        o.addProperty("peak",samples[samples.length-1]/1e6);
        last=now;ticks=n;
        long count=reads.getAndSet(0),sum=chunkTotal.getAndSet(0);
        o.addProperty("chunks",count);
        o.addProperty("chunkMs",count==0?0:sum/1e6/count);
        o.addProperty("chunkPeak",max.getAndSet(0)/1e6);
        long gc=0,gcMs=0;
        for(var b:ManagementFactory.getGarbageCollectorMXBeans()){
            gc+=Math.max(0,b.getCollectionCount());gcMs+=Math.max(0,b.getCollectionTime());
        }
        o.addProperty("gc",gc);o.addProperty("gcMs",gcMs);
        var heap=ManagementFactory.getMemoryMXBean().getHeapMemoryUsage();
        o.addProperty("heap",heap.getUsed()/1048576);o.addProperty("heapMax",heap.getMax()/1048576);
        JsonObject players=new JsonObject();
        for(var player:server.getPlayerList().getPlayers()){
            JsonObject p=new JsonObject();
            p.addProperty("x",(int)Math.floor(player.getX()));p.addProperty("z",(int)Math.floor(player.getZ()));
            p.addProperty("dimension",player.level().dimension().identifier().toString());
            players.add(player.getUUID().toString(),p);
        }
        o.add("players",players);
        return o;
    }
}
