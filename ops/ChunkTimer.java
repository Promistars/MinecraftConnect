package xyz.friendsmc.pulse.mixin;
import java.util.concurrent.CompletableFuture;
import net.minecraft.server.level.ChunkMap;
import net.minecraft.world.level.ChunkPos;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Unique;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;
import xyz.friendsmc.pulse.Pulse;

@Mixin(ChunkMap.class)
abstract class ChunkTimer {
    @Unique private static final ThreadLocal<Long> friendsmcClock = new ThreadLocal<>();
    @Inject(method="scheduleChunkLoad",at=@At("HEAD"))
    private void friendsmcStart(ChunkPos location,CallbackInfoReturnable<CompletableFuture<?>> result){
        friendsmcClock.set(System.nanoTime());
    }
    @Inject(method="scheduleChunkLoad",at=@At("RETURN"))
    private void friendsmcEnd(ChunkPos location,CallbackInfoReturnable<CompletableFuture<?>> result){
        Long start=friendsmcClock.get();friendsmcClock.remove();
        if(start!=null && result.getReturnValue()!=null)
            result.getReturnValue().whenComplete((_,_)->Pulse.sampled(System.nanoTime()-start));
    }
}
