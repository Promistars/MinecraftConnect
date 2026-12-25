package xyz.friendsmc.ore;

import net.fabricmc.api.ClientModInitializer;
import net.fabricmc.fabric.api.client.event.lifecycle.v1.ClientTickEvents;
import net.fabricmc.fabric.api.client.keymapping.v1.KeyMappingContext;
import net.fabricmc.fabric.api.client.keymapping.v1.KeyMappingHelper;
import net.fabricmc.fabric.api.resource.v1.ResourceLoader;
import net.fabricmc.fabric.api.resource.v1.pack.PackActivationType;
import net.fabricmc.loader.api.FabricLoader;
import net.minecraft.client.KeyMapping;
import net.minecraft.client.Minecraft;
import net.minecraft.network.chat.Component;
import net.minecraft.resources.Identifier;
import com.mojang.blaze3d.platform.InputConstants;

public final class OrePack implements ClientModInitializer {
    private static final String MOD = "friendsmc_layers";
    private static final String TITLE = "FriendsMC · 矿透";
    private static final Identifier ID = Identifier.fromNamespaceAndPath(MOD, "ore_view");
    private static boolean loading;
    private static KeyMapping key;

    @Override
    public void onInitializeClient() {
        var owner = FabricLoader.getInstance().getModContainer(MOD).orElseThrow();
        if (!ResourceLoader.registerBuiltinPack(ID, owner, Component.literal(TITLE), PackActivationType.NORMAL)) {
            System.err.println("Missing built-in ore resource pack");
            return;
        }
        key = KeyMappingHelper.registerKeyMapping(new KeyMapping("key.friendsmc.ore", InputConstants.KEY_F8,
            KeyMapping.Category.MISC), KeyMappingContext.IN_GAME);
        ClientTickEvents.END_CLIENT_TICK.register(mc -> {
            if (mc.player != null && mc.level != null && KeyMappingContext.IN_GAME.isActive(mc)) handleKey(mc);
            else while (key.consumeClick()) { }
        });
    }

    static void handleKey(Minecraft mc) {
        if (!key.consumeClick()) return;
        while (key.consumeClick()) { }
        if (loading) return;
        var repo = mc.getResourcePackRepository();
        String id = ID.toString();
        if (!repo.isAvailable(id)) {
            notify(mc, "missing");
            return;
        }
        boolean enable = !repo.getSelectedIds().contains(id);
        if (!(enable ? repo.addPack(id) : repo.removePack(id))) return;
        loading = true;
        mc.reloadResourcePacks().whenCompleteAsync((v,error) -> {
            loading = false;
            boolean selected = repo.getSelectedIds().contains(id);
            notify(mc, error == null && selected == enable ? (selected ? "on" : "off") : "failed");
        }, mc);
    }

    private static void notify(Minecraft mc, String state) {
        if (mc.player != null) mc.player.sendOverlayMessage(Component.translatable("ore.friendsmc." + state));
    }
}
