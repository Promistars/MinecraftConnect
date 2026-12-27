package mc.chatpolicy;

import com.chat.upgrade.client.ChatUpgradeConfig;
import java.util.concurrent.CompletableFuture;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.Redirect;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

/** Leave the optional native multimedia backend lazy while video uploads are disabled. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.ChatUpgradeClientBootstrap", remap = false)
abstract class ClientDefaults {
    @Redirect(method = "init", at = @At(value = "INVOKE",
        target = "Lcom/chat/upgrade/client/plugin/FfmpegNativeBootstrap;warmupAsync()Ljava/util/concurrent/CompletableFuture;"))
    private static CompletableFuture<Boolean> lazyMedia() {
        return CompletableFuture.completedFuture(false);
    }

    @Inject(method = "init", at = @At("TAIL"))
    private static void directByDefault(CallbackInfo info) {
        ChatUpgradeConfig cfg = ChatUpgradeConfig.get();
        cfg.uploadMode = ChatUpgradeConfig.UploadMode.SERVER;
        cfg.appearance.showPlayerAvatars = true;
        cfg.maxUploadBytes = Math.min(cfg.maxUploadBytes, 2 * 1024 * 1024);
    }
}
