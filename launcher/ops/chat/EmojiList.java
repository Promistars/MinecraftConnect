package mc.chatpolicy;

import java.util.concurrent.atomic.AtomicReference;
import com.chat.upgrade.client.emoji.EmojiCatalog;
import com.chat.upgrade.client.emoji.TwikooOwoRegistry;
import mc.chatstartup.PixelEmoji;
import org.spongepowered.asm.mixin.Final;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.Shadow;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** Overlay the built-in group for both the picker and the incoming token resolver. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.emoji.TwikooOwoRegistry", remap = false)
abstract class EmojiList {
    @Shadow @Final private static AtomicReference<EmojiCatalog> CATALOG;
    @Shadow private static volatile long lastRefreshAttemptAtMs;

    @Inject(method = "catalog", at = @At("RETURN"), cancellable = true)
    private static void withLocalGroup(CallbackInfoReturnable<EmojiCatalog> result) {
        result.setReturnValue(PixelEmoji.merge(result.getReturnValue()));
    }

    // Keep the standard ten-minute interval for a usable catalog. For an empty
    // cache, only retry on use, with the registry's own in-flight check.
    @Inject(method = "refreshIfExpired", at = @At("RETURN"))
    private static void retryEmptyList(CallbackInfo callback) {
        if (System.currentTimeMillis() - lastRefreshAttemptAtMs > 60_000L && CATALOG.get().isEmpty()) {
            TwikooOwoRegistry.refreshAsync();
        }
    }
}
