package mc.chatpolicy;

import java.io.IOException;
import java.util.Optional;
import com.chat.upgrade.client.emoji.EmojiImageCache.CachedPayload;
import com.chat.upgrade.client.media.MediaFetchSupport.FetchPayload;
import mc.chatstartup.PixelEmoji;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.Redirect;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** Only our own precomputed loader keys can resolve to packaged PNGs. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.emoji.EmojiImageCache", remap = false)
abstract class EmojiFiles {
    @Inject(method = "readOrDownload", at = @At("HEAD"), cancellable = true)
    private static void localIcon(String key, int limit, CallbackInfoReturnable<Optional<CachedPayload>> result)
            throws IOException {
        String path = PixelEmoji.resource(key);
        if (path == null) return;
        try (var stream = PixelEmoji.class.getResourceAsStream(path)) {
            if (stream == null) throw new IOException("Missing bundled emoji");
            byte[] data = stream.readNBytes(4096);
            if (data.length > limit || stream.read() != -1) {
                result.setReturnValue(Optional.empty());
                return;
            }
            result.setReturnValue(Optional.of(new CachedPayload(data, "image/png", null)));
        }
    }

    @Redirect(method = "readOrDownload", at = @At(value = "INVOKE",
        target = "Lcom/chat/upgrade/client/media/MediaFetchSupport;fetch(Ljava/lang/String;ILjava/lang/String;I)Lcom/chat/upgrade/client/media/MediaFetchSupport$FetchPayload;"))
    private static FetchPayload iconSource(String url, int seconds, String label, int limit) {
        return PixelEmoji.fetchImage(url, seconds, label, limit);
    }
}
