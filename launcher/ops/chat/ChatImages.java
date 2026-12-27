package mc.chatpolicy;

import com.chat.upgrade.client.net.servermedia.ServerMediaClient;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

/** A server image request is in flight only until its complete payload arrives. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.media.image.ImageLoader", remap = false)
abstract class ChatImages {
    @Inject(method = "loadFromBytes", at = @At("TAIL"))
    private static void imageReceived(String url, byte[] payload, String contentType, String fingerprint,
            CallbackInfo info) {
        // ImageLoader has created its cache entry before this hook. Leave the
        // decoded image cached, but allow a new fetch if that texture is evicted.
        if (payload != null && ServerMediaClient.isServerMediaUrl(url))
            ServerMediaClient.forgetRequestForUrl(url);
    }
}
