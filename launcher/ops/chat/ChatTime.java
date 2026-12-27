package mc.chatpolicy;

import com.chat.upgrade.client.ui.chat.state.ChatMessageMetadata;
import com.chat.upgrade.client.ui.chat.state.ChatTimelineProjection;
import com.chat.upgrade.client.ui.chat.surface.ChatAppearanceSnapshot;
import com.chat.upgrade.client.ui.chat.viewport.RichChatBounds;
import com.chat.upgrade.client.ui.chat.viewport.RichChatMessageLayout;
import com.chat.upgrade.client.ui.chat.viewport.RichChatViewportMetrics;
import com.chat.upgrade.client.ui.render.UiPrimitives;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.screens.ChatScreen;
import net.minecraft.client.gui.Font;
import net.minecraft.client.gui.GuiGraphicsExtractor;
import net.minecraft.network.chat.Component;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.Redirect;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

/** Keep Chat Upgrade's true timestamp and expose it on demand in focused chat only. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.ui.chat.scene.ChatSceneRenderer", remap = false)
abstract class ChatTime {
    @Redirect(method = "paintMetadata", at = @At(value = "INVOKE",
        target = "Lcom/chat/upgrade/client/ui/chat/state/ChatMessageMetadata;timestamp(Lcom/chat/upgrade/client/ui/chat/state/ChatTimelineProjection;)Ljava/lang/String;"))
    private static String noInlineTime(ChatTimelineProjection line) {
        return "";
    }

    // The open composer has a single translucent panel. Outside it, keep each
    // temporary message legible without darkening unused space across the HUD.
    @Inject(method = "paintVanillaMessageBackground", at = @At("HEAD"), cancellable = true)
    private static void compactBackdrop(GuiGraphicsExtractor graphics, RichChatMessageLayout line,
            ChatAppearanceSnapshot appearance, int offsetY, float alpha, float opacity, CallbackInfo info) {
        if (appearance.message().lineBackground() != 0xFF091E28
                || (appearance.surface().panelBackground() & 0xFFFFFF) != 0x081A24
                || (appearance.surface().panelBackground() >>> 24) == 0) return;
        info.cancel();
        if (Minecraft.getInstance().gui.screen() instanceof ChatScreen) return;
        RichChatBounds body = line.visualBounds(), avatar = line.identityBounds();
        int left = avatar == null ? body.left() : Math.min(body.left(), avatar.left());
        int right = avatar == null ? body.right() : Math.max(body.right(), avatar.right());
        int inset = Math.min(appearance.messageGap(), appearance.groupGap()) >= 2 ? 1 : 0;
        var rect = new RichChatBounds(Math.max(line.bounds().left(), left - 3), line.bounds().top() + offsetY - inset,
                Math.min(line.bounds().right(), right + 4), line.bounds().bottom() + offsetY + inset);
        int fill = UiPrimitives.withOpacity(appearance.message().lineBackground(), alpha * Math.min(1F, opacity * 1.32F));
        if (UiPrimitives.visible(fill)) UiPrimitives.paintBox(graphics, rect, 2, 0, fill, 0);
    }

    @Inject(method = "paintMetadata", at = @At("TAIL"))
    private static void showTimeOnName(GuiGraphicsExtractor graphics, Font font, RichChatViewportMetrics metrics,
            RichChatMessageLayout message, ChatAppearanceSnapshot appearance, int offsetY, float alpha, CallbackInfo info) {
        RichChatBounds name = message.metadataBounds(), avatar = message.identityBounds();
        if (!metrics.focused() || name == null || alpha <= 0.01F) return;
        var pose = graphics.pose();
        if (pose.m00() <= 0 || pose.m11() <= 0) return;
        // The panel has its own chat scale, translation and scroll offset.
        int x = (int) Math.floor((graphics.mouseX() - pose.m20()) / pose.m00());
        int y = (int) Math.floor((graphics.mouseY() - pose.m21()) / pose.m11());
        if (y < metrics.chatBottom() - metrics.visibleHeight() || y >= metrics.chatBottom()
                || (!name.contains(x, y - offsetY) && (avatar == null || !avatar.contains(x, y - offsetY)))) return;
        String time = ChatMessageMetadata.timestamp(message.timeline());
        if (!time.isBlank()) {
            // Reuse the last visible text row if the first one is full. Never
            // reserve space or reflow text when the pointer enters or leaves.
            int right = metrics.textLeft() + metrics.textWidth() - 4;
            int width = font.width(time);
            int row = name.top() + offsetY;
            int occupied = message.visualBounds().right();
            if (occupied + 8 + width > right && !message.nodes().isEmpty()) {
                var last = message.nodes().getLast();
                if (last.text() != null && last.bounds().top() > name.top()
                        && last.bounds().bottom() + offsetY <= metrics.chatBottom()) {
                    row = last.bounds().top() + offsetY;
                    occupied = last.bounds().right();
                }
            }
            if (occupied + 8 + width <= right && row >= metrics.chatBottom() - metrics.visibleHeight()
                    && row + font.lineHeight <= metrics.chatBottom()) {
                graphics.text(font, time, right - width, row,
                        UiPrimitives.withOpacity(0xFFB4CFC8, alpha * metrics.textOpacity()), false);
            } else {
                int edge = (int) Math.ceil(pose.m20() + metrics.backgroundRight() * pose.m00());
                boolean beside = edge + width + 22 < graphics.guiWidth();
                int base = (int) Math.ceil(pose.m21() + metrics.chatBottom() * pose.m11());
                // A full-width panel has no room alongside it. Anchor in the
                // middle, clear of the composer buttons at either end.
                int left = (int) Math.floor(pose.m20() + metrics.backgroundLeft() * pose.m00());
                int center = (edge + left - width) / 2 - 12;
                graphics.setTooltipForNextFrame(font, Component.literal(time),
                        beside ? edge : Math.max(0, center), beside ? graphics.mouseY() + 14 : base + 20);
            }
        }
    }
}
