package xyz.friendsmc.view;

import carpet.patches.EntityPlayerMPFake;
import com.google.gson.*;
import java.nio.file.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicBoolean;
import net.fabricmc.api.DedicatedServerModInitializer;
import net.fabricmc.fabric.api.event.lifecycle.v1.*;
import net.minecraft.core.BlockPos;
import net.minecraft.network.protocol.game.*;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.*;
import net.minecraft.server.players.NameAndId;
import net.minecraft.world.level.ChunkPos;

/** Extra, non-persistent tickets follow online builders. All world access stays on the server thread. */
public final class Construction implements DedicatedServerModInitializer {
    private static final Path DIR=Path.of("friendsmc-state");
    private static final int VIEW=20, SIM=17;
    private static final TicketType LOAD=new TicketType(100L,TicketType.PLAYER_LOADING.flags());
    private static final TicketType TICK=new TicketType(101L,TicketType.PLAYER_SIMULATION.flags());
    private record Choice(String revision,Set<UUID> ids) {}
    private record Center(ServerLevel level,ChunkPos pos) {
        void tickets(boolean add) {
            // Radius is measured at FULL (33), two levels outside ENTITY_TICKING (31).
            var cache=level.getChunkSource();
            if(add){
                cache.addTicketWithRadius(LOAD,pos,VIEW+2);
                cache.addTicketWithRadius(TICK,pos,SIM+2);
            }else{
                cache.removeTicketWithRadius(TICK,pos,SIM+2);
                cache.removeTicketWithRadius(LOAD,pos,VIEW+2);
            }
        }
        int ready(){
            int n=0;
            for(int x=pos.x()-SIM;x<=pos.x()+SIM;x++) for(int z=pos.z()-SIM;z<=pos.z()+SIM;z++){
                ChunkPos chunk=new ChunkPos(x,z);
                if(level.areEntitiesActuallyLoadedAndTicking(chunk)
                   && level.isPositionEntityTicking(new BlockPos(x*16+8,64,z*16+8))
                   && level.getChunkSource().isPositionTicking(chunk.pack()))n++;
            }
            return n;
        }
    }
    private static final Map<ServerPlayer,ServerLevel> builders=new IdentityHashMap<>();
    private Set<Center> centers=Set.of();
    private Choice choice=new Choice("",Set.of());
    private int ticks;
    private final AtomicBoolean pending=new AtomicBoolean();
    private final ScheduledExecutorService io=Executors.newSingleThreadScheduledExecutor(r->{
        var thread=new Thread(r,"FriendsMC-construction");thread.setDaemon(true);return thread;
    });
    static boolean active(ServerPlayer p){return builders.containsKey(p);}
    static int radius(ServerPlayer p){return Math.clamp(p.requestedViewDistance(),2,VIEW);}
    private static boolean real(ServerPlayer p){return !(p instanceof EntityPlayerMPFake);}
    public void onInitializeServer(){
        ServerLifecycleEvents.SERVER_STARTED.register(s->io.scheduleWithFixedDelay(()->poll(s),0,2,TimeUnit.SECONDS));
        ServerTickEvents.START_SERVER_TICK.register(s->{
            if(!choice.ids.isEmpty()||!builders.isEmpty())update(s,++ticks%20==0);
        });
        ServerLifecycleEvents.SERVER_STOPPING.register(s->{
            io.shutdown();
            centers.forEach(c->c.tickets(false));
            centers=Set.of();builders.clear();
        });
    }
    private void update(MinecraftServer server,boolean refresh){
        var list=server.getPlayerList();
        Set<Center> next=new HashSet<>();
        Map<ServerPlayer,ServerLevel> online=new IdentityHashMap<>();
        for(var player:list.getPlayers()){
            boolean enabled=choice.ids.contains(player.getUUID()) && real(player)
                && list.getWhiteList().isWhiteListed(new NameAndId(player.getUUID(),player.getGameProfile().name()));
            if(enabled){
                online.put(player,player.level());
                next.add(new Center(player.level(),player.chunkPosition()));
            }
            if(enabled ? builders.get(player)!=player.level() : active(player)){
                player.connection.send(new ClientboundSetChunkCacheRadiusPacket(enabled?VIEW:list.getViewDistance()));
                player.connection.send(new ClientboundSetSimulationDistancePacket(enabled?SIM:list.getSimulationDistance()));
            }
        }
        for(var c:next)if(refresh||!centers.contains(c))c.tickets(true);
        for(var c:centers)if(!next.contains(c))c.tickets(false);
        centers=next;builders.clear();builders.putAll(online);
    }
    private Choice read() throws Exception {
        Path file=DIR.resolve("construction.json");
        if(Files.notExists(file))return new Choice("",Set.of());
        if(!Files.isRegularFile(file,LinkOption.NOFOLLOW_LINKS)||Files.size(file)>65536)throw new IllegalArgumentException();
        JsonObject config=JsonParser.parseString(Files.readString(file)).getAsJsonObject();
        String rev=config.get("revision").getAsString();
        if(!rev.matches("[a-f0-9]{16}"))throw new IllegalArgumentException();
        Set<UUID> ids=new HashSet<>();
        for(var id:config.getAsJsonArray("players"))ids.add(UUID.fromString(id.getAsString()));
        return new Choice(rev,ids);
    }
    private void poll(MinecraftServer server){
        if(!pending.compareAndSet(false,true))return;
        try{
            Files.createDirectories(DIR);
            Choice desired=read();
            server.execute(()->{
                try{
                    if(io.isShutdown())return;
                    choice=desired;update(server,false);
                    JsonObject status=new JsonObject(),players=new JsonObject();
                    status.addProperty("at",System.currentTimeMillis()/1000);
                    status.addProperty("pid",ProcessHandle.current().pid());
                    status.addProperty("revision",choice.revision);
                    status.add("players",players);
                    Map<Center,Integer> counts=new HashMap<>();
                    for(var p:builders.keySet()){
                        JsonObject data=new JsonObject();
                        var center=new Center(p.level(),p.chunkPosition());
                        data.addProperty("readyChunks",counts.computeIfAbsent(center,Center::ready));
                        data.addProperty("view",radius(p));
                        players.add(p.getUUID().toString(),data);
                    }
                    if(!io.isShutdown())io.execute(()->publish(status));
                }finally{pending.set(false);}
            });
        }catch(Exception e){pending.set(false);System.err.println("[FriendsMC] Construction settings unavailable");}
    }
    private void publish(JsonObject status){
        try{
            Path tmp=Files.createTempFile(DIR,".construction-",".tmp");
            try{
                Files.writeString(tmp,status.toString());
                Files.move(tmp,DIR.resolve("construction-status.json"),StandardCopyOption.ATOMIC_MOVE,StandardCopyOption.REPLACE_EXISTING);
            }finally{Files.deleteIfExists(tmp);}
        }catch(Exception e){System.err.println("[FriendsMC] Construction status unavailable");}
    }
}
