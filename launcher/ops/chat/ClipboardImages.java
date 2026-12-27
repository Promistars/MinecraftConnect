package mc.chatpolicy;

import com.chat.upgrade.client.ChatUpgradeConfig;
import com.chat.upgrade.client.ui.chat.input.AttachmentDraftResolver.ResolveResult;
import com.chat.upgrade.client.upload.LocalImageSources;
import java.awt.RenderingHints;
import java.awt.image.BufferedImage;
import java.io.*;
import java.util.Optional;
import javax.imageio.ImageIO;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Redirect;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** Resize only PNGs created by the clipboard reader, before preview and upload. */
@Pseudo
@Mixin(targets="com.chat.upgrade.client.ui.chat.input.AttachmentDraftResolver", remap=false)
abstract class ClipboardImages {
    @Redirect(method="fromClipboard", at=@At(value="INVOKE",
        target="Lcom/chat/upgrade/client/upload/LocalImageSources;readClipboardImagePngBytes()Ljava/util/Optional;"))
    private static Optional<byte[]> fitClipboard() {
        var input = LocalImageSources.readClipboardImagePngBytes();
        int limit = Math.min(ChatUpgradeConfig.get().maxUploadBytes, 2 * 1024 * 1024);
        if (input.isEmpty() || input.get().length <= limit || limit <= 0) return input;
        byte[] data = input.get();
        if (data.length > 48 * 1024 * 1024 || data.length < 24) return input;
        var header = java.nio.ByteBuffer.wrap(data);
        long width = header.getInt(16), height = header.getInt(20);
        if (width < 1 || height < 1 || width * height > 16777216L) return input;
        try {
            var original = ImageIO.read(new ByteArrayInputStream(data));
            if (original == null) return input;
            double scale = 1;
            for (int i=0; i<4; i++) {
                scale *= Math.min(.90, .95 * Math.sqrt((double)limit / data.length));
                var resized = new BufferedImage(Math.max(1,(int)(width*scale)), Math.max(1,(int)(height*scale)),
                    original.getColorModel().hasAlpha() ? BufferedImage.TYPE_INT_ARGB : BufferedImage.TYPE_INT_RGB);
                var graphics = resized.createGraphics();
                try {
                    graphics.setRenderingHint(RenderingHints.KEY_INTERPOLATION, RenderingHints.VALUE_INTERPOLATION_BILINEAR);
                    graphics.drawImage(original,0,0,resized.getWidth(),resized.getHeight(),null);
                } finally { graphics.dispose(); }
                var buffer = new ByteArrayOutputStream();
                if (!ImageIO.write(resized,"png",buffer)) return input;
                data = buffer.toByteArray();
                if (data.length <= limit) return Optional.of(data);
            }
        } catch (IOException | RuntimeException ignored) {
            // Preserve the original size error, never fall back to an external host.
        }
        return input;
    }

    @Inject(method="fromClipboard", at=@At("RETURN"), cancellable=true)
    private static void showPasteError(CallbackInfoReturnable<ResolveResult> callback) {
        var result = callback.getReturnValue();
        if (!result.consumesInput() && result.message().isPresent())
            callback.setReturnValue(ResolveResult.consumedMessage(result.message().get()));
    }
}
