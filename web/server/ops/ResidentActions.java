package mc.resident;

import boat.carpetorgaddition.periodic.fakeplayer.FakePlayerSerializer;
import boat.carpetorgaddition.periodic.fakeplayer.action.ActionSerializeType;
import boat.carpetorgaddition.periodic.fakeplayer.action.FakePlayerActionSerializer;
import carpet.patches.EntityPlayerMPFake;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import dev.dubhe.gugle.carpet.GcaSetting;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.LinkOption;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.HashMap;
import java.util.Map;
import java.util.Set;
import java.util.stream.Collectors;
import net.fabricmc.api.DedicatedServerModInitializer;
import net.fabricmc.fabric.api.event.lifecycle.v1.ServerLifecycleEvents;
import net.fabricmc.fabric.api.event.lifecycle.v1.ServerTickEvents;
import net.minecraft.server.MinecraftServer;
import net.minecraft.world.level.storage.LevelResource;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.phys.HitResult;
import net.minecraft.world.phys.BlockHitResult;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

/** GCA handles login and the Carpet action pack. Only resume an existing COA task once. */
public final class ResidentActions implements DedicatedServerModInitializer {
    private static final Logger LOG = LoggerFactory.getLogger("ResidentActions");
    private static final Set<String> TASKS = java.util.Arrays.stream(ActionSerializeType.values())
        .filter(type -> type != ActionSerializeType.STOP).map(ActionSerializeType::getSerializedName)
        .collect(Collectors.toUnmodifiableSet());
    private record Task(String uuid, String dimension, double x, double y, double z, float pitch, float yaw,
                        boolean hadTable, JsonObject action) {}
    private final Map<String,Task> pending = new HashMap<>();
    private int ticks;
    private boolean running;
    private static final String FILE = "serverconfig/resident-actions.json";

    @Override public void onInitializeServer() {
        ServerLifecycleEvents.SERVER_STARTING.register(this::load);
        ServerTickEvents.START_SERVER_TICK.register(this::resume);
        ServerLifecycleEvents.SERVER_STARTED.register(_ -> running = true);
        ServerLifecycleEvents.BEFORE_SAVE.register((server, _, _) -> {
            if (running && pending.isEmpty()) save(server);
        });
        ServerLifecycleEvents.SERVER_STOPPING.register(server -> {
            if (running) save(server);
            running = false;
            pending.clear();
        });
    }

    // COA deduplicates identical history entries. Keep only the latest active tasks in this world.
    private static void save(MinecraftServer server) {
        Path dst = server.getWorldPath(LevelResource.ROOT).resolve(FILE);
        try {
            var tasks = new JsonObject();
            if (GcaSetting.fakePlayerResident && GcaSetting.fakePlayerReloadAction) {
                for (var player : server.getPlayerList().getPlayers()) {
                    if (!(player instanceof EntityPlayerMPFake bot) || bot.isAShadow) continue;
                    try {
                        if (!new FakePlayerActionSerializer(bot).hasAction()) continue;
                        var data = new FakePlayerSerializer(bot).toJson();
                        var task = new JsonObject();
                        for (var key : Set.of("data_version", "dimension", "pos", "direction",
                                              "gamemode", "flying", "script_action"))
                            task.add(key, data.get(key));
                        task.addProperty("uuid", bot.getUUID().toString());
                        task.addProperty("hadTable", bot.containerMenu instanceof net.minecraft.world.inventory.CraftingMenu);
                        tasks.add(bot.getGameProfile().name(), task);
                    } catch (RuntimeException e) {
                        LOG.warn("Skipping unavailable task ({})", e.getClass().getSimpleName());
                    }
                }
            }
            Files.createDirectories(dst.getParent());
            Path tmp = Files.createTempFile(dst.getParent(), "resident-actions-", ".tmp");
            try {
                Files.writeString(tmp, tasks.toString());
                Files.move(tmp, dst, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
            } finally {
                Files.deleteIfExists(tmp);
            }
        } catch (IOException | RuntimeException e) {
            LOG.warn("Could not save resident tasks ({})", e.getClass().getSimpleName());
        }
    }

    private static JsonObject read(Path path) throws IOException {
        if (!Files.isRegularFile(path, LinkOption.NOFOLLOW_LINKS) || Files.size(path) > 4194304)
            throw new IOException("Invalid snapshot");
        return JsonParser.parseString(Files.readString(path)).getAsJsonObject();
    }

    // Only on first installation, import a same-shutdown COA record. Never load startup commands.
    private static JsonObject initial(Path root, Path gca) throws IOException {
        Path history = root.resolve("config/carpet-org-addition/player_data/graveyard");
        if (!Files.isDirectory(history)) return new JsonObject();
        try (var entries = Files.list(history)) {
            var latest = entries.filter(p -> p.getFileName().toString().matches(
                "resident_[0-9]{4}-[0-9]{2}-[0-9]{2}_[0-9]{2}-[0-9]{2}-[0-9]{2}\\.json"))
                .max(Path::compareTo);
            if (latest.isEmpty()) return new JsonObject();
            Path coa = latest.get();
            // Never fall back to an older task when an operator stopped it or the server crashed.
            long delta = Files.getLastModifiedTime(coa).toMillis() - Files.getLastModifiedTime(gca).toMillis();
            if (Math.abs(delta) > 10000L) return new JsonObject();
            var records = read(coa);
            if (records.get("data_version").getAsInt() != 3) return new JsonObject();
            return records.getAsJsonObject("players");
        }
    }

    private void load(MinecraftServer server) {
        pending.clear();
        running = false;
        ticks = 0;
        Path root = server.getWorldPath(LevelResource.ROOT).toAbsolutePath().normalize();
        Path gca = root.resolve("serverconfig/guglecarpetaddition/residents.json");
        if (!Files.isRegularFile(gca)) return;
        try {
            Path saved = root.resolve(FILE);
            boolean first = Files.notExists(saved, LinkOption.NOFOLLOW_LINKS);
            var previous = first ? initial(root, gca) : read(saved);
            var residents = read(gca);
            for (String name : residents.keySet()) {
                if (!previous.has(name)) continue;
                try {
                    Task task = matched(name, residents.getAsJsonObject(name), previous.getAsJsonObject(name), first);
                    if (task != null) pending.put(name, task);
                } catch (RuntimeException e) {
                    LOG.warn("Ignoring invalid task record ({})", e.getClass().getSimpleName());
                }
            }
            if (!pending.isEmpty()) LOG.info("Matched {} saved COA tasks", pending.size());
        } catch (IOException | RuntimeException e) {
            pending.clear();
            LOG.warn("Could not read resident tasks ({})", e.getClass().getSimpleName());
        }
    }

    private static Task matched(String name, JsonObject g, JsonObject c, boolean first) {
        if (!name.equals(g.get("name").getAsString()) || c.get("data_version").getAsInt() != 6
                || !g.get("dimension").equals(c.get("dimension")) || !g.get("mode").equals(c.get("gamemode"))
                || !g.get("flying").equals(c.get("flying"))) return null;
        JsonObject action = c.getAsJsonObject("script_action");
        if (action.size() != 1 || !TASKS.contains(action.keySet().iterator().next())) return null;
        var pos = g.getAsJsonArray("pos");
        var other = c.getAsJsonObject("pos");
        double x = pos.get(0).getAsDouble(), y = pos.get(1).getAsDouble(), z = pos.get(2).getAsDouble();
        if (x != other.get("x").getAsDouble() || y != other.get("y").getAsDouble()
                || z != other.get("z").getAsDouble()) return null;
        var rot = g.getAsJsonArray("facing");
        var dir = c.getAsJsonObject("direction");
        if (rot.get(0).getAsFloat() != dir.get("pitch").getAsFloat()
                || rot.get(1).getAsFloat() != dir.get("yaw").getAsFloat()) return null;
        return new Task(first ? null : c.get("uuid").getAsString(), g.get("dimension").getAsString(), x, y, z,
                        rot.get(0).getAsFloat(), rot.get(1).getAsFloat(), !first && c.get("hadTable").getAsBoolean(), action);
    }

    // A recipe can only use a workbench at normal reach, directly under the crosshair.
    private static void openTable(EntityPlayerMPFake bot) {
        if (bot.containerMenu != bot.inventoryMenu || bot.isSpectator()) return;
        if (!(bot.pick(bot.blockInteractionRange(), 1f, false) instanceof BlockHitResult hit)
                || hit.getType() != HitResult.Type.BLOCK) return;
        var pos = hit.getBlockPos();
        var state = bot.level().getBlockState(pos);
        if (state.getBlock() != Blocks.CRAFTING_TABLE) return;
        var menu = state.getMenuProvider(bot.level(), pos);
        if (menu != null) bot.openMenu(menu);
    }

    private void resume(MinecraftServer server) {
        if (pending.isEmpty()) return;
        if (++ticks > 600 || !GcaSetting.fakePlayerResident || !GcaSetting.fakePlayerReloadAction) {
            pending.clear();
            return;
        }
        var it = pending.entrySet().iterator();
        while (it.hasNext()) {
            var entry = it.next();
            String name = entry.getKey();
            Task task = entry.getValue();
            try {
                var player = server.getPlayerList().getPlayerByName(name);
                if (player == null) continue;
                it.remove();
                if (!(player instanceof EntityPlayerMPFake bot) || bot.isAShadow
                        || !name.equals(bot.getGameProfile().name())
                        || (task.uuid != null && !bot.getUUID().toString().equals(task.uuid))
                        || task.pitch != bot.getXRot() || task.yaw != bot.getYRot()
                        || !task.dimension.equals(bot.level().dimension().identifier().toString())
                        || task.x != bot.getX() || task.y != bot.getY() || task.z != bot.getZ()
                        || new FakePlayerActionSerializer(bot).hasAction()) continue;
                var action = new FakePlayerActionSerializer(server, task.action);
                if (!action.hasAction()) continue;
                if (task.hadTable && task.action.has(ActionSerializeType.CRAFTING_TABLE_CRAFT.getSerializedName())) openTable(bot);
                action.startAction(bot);
                LOG.info("Resumed one COA task");
            } catch (RuntimeException e) {
                LOG.warn("Skipped resident task ({})", e.getClass().getSimpleName());
            }
        }
    }
}
