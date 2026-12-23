package xyz.friendsmc.view;

import java.util.WeakHashMap;
import carpet.patches.EntityPlayerMPFake;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.util.Util;

/** Tick-thread only. Construction overrides idle reduction until the owner disables it. */
public final class IdleView {
    private static final WeakHashMap<ServerPlayer,IdleView> players = new WeakHashMap<>();
    private static final long IDLE_MS = 300_000L;
    private long last, action;
    private double x, y, z;
    private float yaw, pitch;
    private boolean initialized;

    public static int radius(ServerPlayer player, int normal) {
        if (Construction.active(player)) return Construction.radius(player);
        if (normal <= 4 || player instanceof EntityPlayerMPFake) return normal;
        return players.computeIfAbsent(player, p -> new IdleView()).sample(normal, Util.getMillis(),
            player.getLastActionTime(),player.getX(),player.getY(),player.getZ(),
            player.getYRot(),player.getXRot());
    }

    int sample(int normal, long now, long interaction, double px, double py, double pz,
               float heading, float elevation) {
        if (!initialized || action!=interaction || px!=x || py!=y || pz!=z ||
                heading!=yaw || elevation!=pitch) {
            initialized=true;
            last=now; action=interaction;
            x=px; y=py; z=pz; yaw=heading; pitch=elevation;
        }
        return now-last >= IDLE_MS ? Math.min(normal,4) : normal;
    }
}
