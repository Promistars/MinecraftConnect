package mc.chatpolicy;

import com.chat.upgrade.client.ChatClientConfigRuntime;
import com.chat.upgrade.client.ui.chat.surface.ChatAppearanceSnapshot;
import com.chat.upgrade.client.ui.chat.viewport.RichChatBounds;
import com.chat.upgrade.client.ui.render.UiPrimitives;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.Font;
import net.minecraft.client.gui.GuiGraphicsExtractor;
import net.minecraft.network.chat.Component;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

/** Protect the actual edit line from hotbar items showing through the open chat. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.ui.chat.input.ChatComposerRenderer", remap = false)
abstract class ChatInput {
    @Inject(method = "paintInputPlaceholder", at = @At("HEAD"), cancellable = true)
    private static void inputSurface(GuiGraphicsExtractor graphics, Font font, ChatAppearanceSnapshot appearance,
            RichChatBounds input, String value, Component placeholder, CallbackInfo info) {
        if (graphics == null || font == null || input == null || appearance == null || appearance.vanillaStyleInput()
                || appearance.message().lineBackground() != 0xFF091E28
                || (appearance.surface().panelBackground() & 0xFFFFFF) != 0x081A24
                || (appearance.surface().panelBackground() >>> 24) == 0) return;
        var field = new RichChatBounds(input.left() - 3, input.top() - 5, input.right() + 3, input.bottom() + 5);
        UiPrimitives.paintBox(graphics, field, 3, 1, 0xFA102630, 0xFC36535A);
        if (value == null || !value.isEmpty() || placeholder == null
                || !ChatClientConfigRuntime.uiPreferences().inputPlaceholder().isBlank()
                || !"zh_cn".equals(Minecraft.getInstance().getLanguageManager().getSelected())) return;
        String hint = font.plainSubstrByWidth("输入消息，或按 Ctrl + V 粘贴图片", Math.max(0, input.width()));
        graphics.text(font, hint, input.left(), input.top(), 0xFFA4BDBE, false);
        info.cancel();
    }
}
