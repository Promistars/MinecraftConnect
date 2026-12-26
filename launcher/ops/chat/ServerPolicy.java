package mc.chatpolicy;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** Reject video before an upload slot or chunk buffer is allocated. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.server.ServerUploadRegistry", remap = false)
abstract class ServerPolicy {
    @Inject(method = "isSupportedType", at = @At("HEAD"), cancellable = true)
    private static void checkUpload(String type, CallbackInfoReturnable<Boolean> result) {
        if ("video".equalsIgnoreCase(type)) result.setReturnValue(false);
    }
}
