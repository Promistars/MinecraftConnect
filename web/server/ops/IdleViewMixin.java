package xyz.friendsmc.view.mixin;

import net.minecraft.server.level.ChunkMap;
import net.minecraft.server.level.ServerPlayer;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;
import xyz.friendsmc.view.IdleView;

@Mixin(ChunkMap.class)
abstract class IdleViewMixin {
    @Inject(method="getPlayerViewDistance", at=@At("RETURN"), cancellable=true)
    private void friendsmcIdleView(ServerPlayer player, CallbackInfoReturnable<Integer> result) {
        int normal = result.getReturnValueI();
        int radius = IdleView.radius(player, normal);
        if (radius != normal) result.setReturnValue(radius);
    }
}
