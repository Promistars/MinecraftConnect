package mc.chatpolicy;

import com.chat.upgrade.client.ChatUpgradeConfig;
import com.chat.upgrade.client.ui.chat.surface.ChatPanelGeometry;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Redirect;

/** Leave space above automatic chat for the minimap and the small status overlay. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.ui.chat.surface.ChatSurfaceController", remap = false)
abstract class ChatPanel {
    @Redirect(method = {"ensureGeometryLoaded", "applyGeometryConstraints"}, at = @At(value = "INVOKE",
        target = "Lcom/chat/upgrade/client/ui/chat/surface/ChatPanelGeometry;restore(IIIIIIZIZ)Lcom/chat/upgrade/client/ui/chat/surface/ChatPanelGeometry;"))
    private static ChatPanelGeometry reserveHud(int screenWidth, int screenHeight, int left, int offset,
            int width, int height, boolean automatic, int bottomInset, boolean margins,
            ChatUpgradeConfig config, int viewportWidth, int viewportHeight) {
        ChatPanelGeometry bounds = ChatPanelGeometry.restore(screenWidth, screenHeight, left, offset, width,
                height, automatic, bottomInset, margins);
        if (!automatic || !margins || left != ChatPanelGeometry.DEFAULT_LEFT
                || config == null || config.appearance == null
                || config.appearance.vanillaStyleInput || config.appearance.panelBackgroundColor != 0x081A24
                || config.appearance.messageBackgroundColor != 0x091E28) return bounds;
        // Respect manual resizing. On small displays preserve the message area
        // and leave just the status text clear of the drag handle.
        int top = Math.min(screenHeight / 3, Math.max(24, bounds.bottom() - 224));
        top = Math.min(top, bounds.bottom() - ChatPanelGeometry.MIN_HEIGHT);
        return top <= bounds.y() ? bounds
                : new ChatPanelGeometry(bounds.x(), top, bounds.width(), bounds.bottom() - top);
    }
}
