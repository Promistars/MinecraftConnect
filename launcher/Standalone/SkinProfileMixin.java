package xyz.friendsmc.layers;

import com.mojang.authlib.GameProfile;
import net.minecraft.client.Minecraft;
import net.minecraft.resources.Identifier;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Pseudo;
import org.spongepowered.asm.mixin.injection.*;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** Resolve the profile via the same player list that supplies the vanilla skin. */
@Pseudo
@Mixin(targets="dev.tr7zw.skinlayers.SkinUtil", remap=false)
abstract class SkinProfileMixin {
    @ModifyVariable(method="getTexture", at=@At("HEAD"), argsOnly=true)
    private static GameProfile useListedSkin(GameProfile profile) {
        if (profile == null) return null;
        var mc=Minecraft.getInstance();
        var listener=mc.getConnection();
        if (listener == null || !mc.isSameThread()) return profile;
        var info=listener.getPlayerInfo(profile.id());
        if (info == null || info.getProfile()==profile) return profile;
        var service=mc.services().sessionService();
        if (service.getPackedTextures(profile)==null && service.getPackedTextures(info.getProfile())!=null)
            return info.getProfile();
        return profile;
    }

    // Keep normal resource-pack handling. No external lookup or negative cache
    // entry while a player has no textures property from the server.
    @Inject(method="getTexture", at=@At(value="INVOKE",
        target="Lnet/minecraft/client/Minecraft;getTextureManager()Lnet/minecraft/client/renderer/texture/TextureManager;"),
        cancellable=true)
    private static void deferMissing(Identifier texture, GameProfile profile,
            @Coerce Object skull, CallbackInfoReturnable<Object> result) {
        if(profile==null || Minecraft.getInstance().services().sessionService().getPackedTextures(profile)==null)
            result.setReturnValue(null);
    }
}