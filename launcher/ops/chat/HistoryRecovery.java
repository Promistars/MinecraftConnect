package mc.chatpolicy;

import com.chat.upgrade.client.history.ChatHistoryStore.HistorySnapshot;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** On disconnect the client may clear the chat HUD before saving. An empty cache
 * cannot be used as a checkpoint for incremental public history delivery. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.history.ChatHistoryStore", remap = false)
abstract class HistoryRecovery {
    @Inject(method = "load", at = @At("RETURN"), cancellable = true)
    private static void recover(String session, CallbackInfoReturnable<HistorySnapshot> result) {
        HistorySnapshot saved = result.getReturnValue();
        if (session != null && session.startsWith("multiplayer:127.0.0.1:")
                && saved != null && saved.messages().isEmpty() && saved.lastExitAtMs() > 0L) {
            result.setReturnValue(new HistorySnapshot(saved.schemaVersion(), 0L, saved.messages()));
        }
    }
}
