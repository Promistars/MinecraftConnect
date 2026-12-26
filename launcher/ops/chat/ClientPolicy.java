package mc.chatpolicy;

import com.chat.upgrade.client.media.model.InlineResourceType;
import com.chat.upgrade.client.net.servermedia.ServerMediaClient;
import com.chat.upgrade.client.upload.ServerUploadProvider;
import java.util.Optional;
import java.util.concurrent.CompletableFuture;
import net.minecraft.client.Minecraft;
import net.minecraft.network.chat.Component;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** Cover paste, picker, drafts and commands. Never send local files to an external host. */
@Pseudo
@Mixin(targets = "com.chat.upgrade.client.upload.UploadRouter", remap = false)
abstract class ClientPolicy {
    @Inject(method = "uploadBytes", at = @At("HEAD"), cancellable = true)
    private static void direct(InlineResourceType type, byte[] data, String filename, String mime,
            CallbackInfoReturnable<CompletableFuture<Optional<String>>> result) {
        String message;
        if (type == InlineResourceType.VIDEO) {
            message = "本服暂未开放视频上传。";
        } else if (data == null || data.length == 0 || data.length > 2 * 1024 * 1024) {
            message = "附件为空或超过 2 MiB，请裁剪或压缩后再发。";
        } else if (!ServerMediaClient.capability().enabled()) {
            message = "服务器直传尚未就绪，附件没有上传。请稍后重试。";
        } else {
            result.setReturnValue(new ServerUploadProvider(type).uploadBytes(data, filename, mime));
            return;
        }
        var client = Minecraft.getInstance();
        client.execute(() -> {
            if (client.player != null) client.player.sendSystemMessage(Component.literal(message));
        });
        result.setReturnValue(CompletableFuture.completedFuture(Optional.empty()));
    }
}
