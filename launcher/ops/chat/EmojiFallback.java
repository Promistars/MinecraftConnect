package mc.chatpolicy;

import com.chat.upgrade.client.emoji.EmojiCatalog;
import mc.chatstartup.PixelEmoji;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Constant;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.ModifyConstant;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** Keep the upstream parser and let the registry persist only real online data. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.emoji.EmojiCatalogStore", remap = false)
abstract class EmojiFallback {
    @ModifyConstant(method = "fetchOnline", constant = @Constant(intValue = 15))
    private static int initialTimeout(int seconds) {
        return Math.min(seconds, 5);
    }

    @Inject(method = "fetchOnline", at = @At("RETURN"), cancellable = true)
    private static void retryCatalog(CallbackInfoReturnable<EmojiCatalog> result) {
        if (!result.getReturnValue().isEmpty()) {
            PixelEmoji.preferRaw = false;
            return;
        }
        EmojiCatalog backup = PixelEmoji.backup();
        if (!backup.isEmpty()) {
            PixelEmoji.preferRaw = true;
            result.setReturnValue(backup);
        }
    }
}
