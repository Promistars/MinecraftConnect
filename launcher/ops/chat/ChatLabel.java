package mc.chatpolicy;

import com.chat.upgrade.client.ui.chat.state.ChatMessageMetadata;
import com.chat.upgrade.client.ui.chat.state.ChatTimelineProjection;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** Include only the visible author when the chat layout reserves the first line. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.ui.chat.state.ChatMessageMetadata", remap = false)
abstract class ChatLabel {
    @Inject(method = "label", at = @At("HEAD"), cancellable = true)
    private static void authorOnly(ChatTimelineProjection line, CallbackInfoReturnable<String> result) {
        result.setReturnValue(ChatMessageMetadata.author(line));
    }
}
