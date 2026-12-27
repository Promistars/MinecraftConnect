package mc.chatpolicy;

import com.chat.upgrade.client.ChatUpgradeConfig;
import com.chat.upgrade.client.media.image.ImageLoader;
import net.minecraft.client.Minecraft;
import com.chat.upgrade.client.ui.chat.surface.ChatAppearanceRuntime;
import com.chat.upgrade.client.ui.chat.viewport.RichChatViewport;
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

    // Chat Upgrade sizes preview textures in pixels per GUI unit. Ordinary
    // window drags change the layout, not the texture resolution. A real GUI
    // scale change still goes through the original rebuild and cleanup.
    @org.spongepowered.asm.mixin.Unique
    private static int chatpolicy$previewScale = -1;

    @Redirect(method = "onClientTick", at = @At(value = "INVOKE",
        target = "Lcom/chat/upgrade/client/media/image/ImageLoader;invalidateTextureCache()V"))
    private static void refreshChatPreviews() {
        var window = Minecraft.getInstance().getWindow();
        if (window.getWidth() <= 0 || window.getHeight() <= 0) return;
        // A resize tick can already have the new framebuffer size but the
        // previous scaled dimensions. Read the game scale directly.
        int scale = window.getGuiScale();
        if (scale > 0 && scale != chatpolicy$previewScale) {
            chatpolicy$previewScale = scale;
            ImageLoader.invalidateTextureCache();
        } else {
            RichChatViewport.invalidateAll();
        }
    }

    @Inject(method = "init", at = @At("TAIL"))
    private static void directByDefault(CallbackInfo info) {
        ChatUpgradeConfig cfg = ChatUpgradeConfig.get();
        cfg.uploadMode = ChatUpgradeConfig.UploadMode.SERVER;
        cfg.appearance.showPlayerAvatars = true;
        // The mod caches the appearance before this initialization hook. Keep local
        // customizations and use a continuous reading surface for the stock preset.
        var style = cfg.appearance;
        if (style.identityNameColor == 0xDDDDDD) style.identityNameColor = 0x8FF0CB;
        if (style.vanillaStyleInput && !style.messageBubbles && !style.doubleLineLayout
                && !style.panelBorderEnabled && style.panelBackgroundOpacityPercent == 0
                && style.messageBackgroundColor == 0 && style.messageBackgroundOpacityPercent == 100
                && style.messageGap == 0 && style.groupGap == 0 && style.cornerRadius == 0) {
            style.messageBackgroundColor = 0x091E28;
            style.panelBackgroundColor = 0x081A24;
            style.panelBackgroundOpacityPercent = 84;
            style.vanillaStyleInput = false;
            style.cornerRadius = 5;
            style.surfaceSeparatorColor = 0x354D53;
            style.scrollbarThumbColor = 0x70AC9C;
            style.messageGap = 3;
            style.groupGap = 3;
        }
        ChatAppearanceRuntime.commit(cfg);
        RichChatViewport.invalidateAll();
        cfg.maxUploadBytes = Math.min(cfg.maxUploadBytes, 2 * 1024 * 1024);
    }
}
