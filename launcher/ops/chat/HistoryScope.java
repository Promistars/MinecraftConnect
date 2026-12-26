package mc.chatpolicy;

import net.minecraft.client.Minecraft;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** Do not show a different profile's local chat cache when a game directory is shared. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.history.ChatHistorySession", remap = false)
abstract class HistoryScope {
    @Inject(method = "resolve", at = @At("RETURN"), cancellable = true)
    private static void byProfile(Minecraft mc, CallbackInfoReturnable<String> result) {
        if (mc != null && result.getReturnValue().startsWith("multiplayer:"))
            result.setReturnValue(result.getReturnValue() + "/" + mc.getUser().getProfileId());
    }
}
