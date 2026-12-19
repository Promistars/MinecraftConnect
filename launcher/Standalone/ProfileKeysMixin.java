package xyz.friendsmc.layers;

import net.minecraft.client.Minecraft;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.ModifyArg;

/** Keep Mojang public-key retrieval and normal texture signature verification
 * when the dedicated launcher uses a local account without online user APIs. */
@Mixin(Minecraft.class)
abstract class ProfileKeysMixin {
    @ModifyArg(method="<init>", at=@At(value="INVOKE",
        target="Lcom/mojang/authlib/services/MinecraftServicesDiscoveryService;create(Ljava/net/Proxy;ZLjava/lang/String;)Lcom/mojang/authlib/services/MinecraftServicesDiscoveryService;"), index=1)
    private static boolean enableServicesKeys(boolean original) {
        return true;
    }
}
