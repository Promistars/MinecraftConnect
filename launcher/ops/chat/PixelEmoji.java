package mc.chatstartup;

import java.io.IOException;
import java.net.URI;
import java.net.URISyntaxException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashMap;
import com.chat.upgrade.ChatUpgrade;
import com.chat.upgrade.client.emoji.EmojiCatalog;
import com.chat.upgrade.client.emoji.EmojiCatalogStore;
import com.chat.upgrade.client.emoji.EmojiImageCache;
import com.chat.upgrade.client.media.MediaFetchSupport;
import com.chat.upgrade.client.media.MediaFetchSupport.FetchPayload;

/** The chat protocol carries only a short text token. Both endpoints resolve it locally. */
public final class PixelEmoji {
    private PixelEmoji() {}
    private static final String ICONS = "/mc/chatstartup/pixels/";
    private static final String PREFIX = EmojiCatalogStore.OWO_JSON_URL.replace("owo.json", "image/");
    private static final String RAW = "https://raw.githubusercontent.com/LoosePrince/Twikoo-Magic/master/";
    public static volatile boolean preferRaw;
    private static final HashMap<String, String> PATHS = new HashMap<>();
    private static final EmojiCatalog.Group PIXELS = bundled();
    private static EmojiCatalog last, combined;

    private static EmojiCatalog.Group bundled() {
        var items = new ArrayList<EmojiCatalog.Item>();
        try (var in = PixelEmoji.class.getResourceAsStream(ICONS + "index.txt")) {
            if (in == null) throw new IOException("Missing emoji index");
            for (String name : new String(in.readAllBytes(), StandardCharsets.UTF_8).lines().toList()) {
                if (name.isBlank()) continue;
                String source = "mc-pixel:v1/" + name;
                String key = EmojiImageCache.loaderUrlFor(source);
                PATHS.put(key, ICONS + items.size() + ".png");
                items.add(new EmojiCatalog.Item("像素-" + name, source, key));
            }
        } catch (IOException error) {
            ChatUpgrade.LOGGER.warn("chat-policy: cannot read bundled emoji index", error);
        }
        return new EmojiCatalog.Group("mc_pixels_v1", "像素表情", items);
    }

    public static String resource(String key) {
        return PATHS.get(key);
    }

    // A catalog is immutable. Rebuild only when a new cached or online list becomes available.
    public static synchronized EmojiCatalog merge(EmojiCatalog catalog) {
        if (catalog == last && combined != null) return combined;
        if (PIXELS.items().isEmpty()) return catalog;
        var groups = new ArrayList<EmojiCatalog.Group>(catalog.groups().size() + 1);
        groups.add(PIXELS);
        groups.addAll(catalog.groups());
        combined = new EmojiCatalog(catalog.sourceUrl(), catalog.updatedAtMs(), groups);
        last = catalog;
        return combined;
    }

    public static EmojiCatalog backup() {
        try {
            var data = MediaFetchSupport.fetch(RAW + "owo.json", 7, "emoji catalog", 2 * 1024 * 1024);
            if (data != null) {
                var catalog = EmojiCatalogStore.parseOwoCatalog(
                        new String(data.body(), StandardCharsets.UTF_8), System.currentTimeMillis());
                if (!catalog.isEmpty()) {
                    ChatUpgrade.LOGGER.info("chat-policy: loaded backup emoji list");
                    return catalog;
                }
            }
        } catch (RuntimeException ignored) {
            // Invalid JSON and oversized responses cannot replace a usable local cache.
        }
        ChatUpgrade.LOGGER.info("chat-policy: emoji sources unavailable, using bundled and cached icons");
        return EmojiCatalog.empty();
    }

    private static boolean validImage(FetchPayload response) {
        if (response == null || response.body() == null || response.body().length < 12) return false;
        byte[] b = response.body();
        return (b[0] == (byte) 137 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G')
                || (b[0] == (byte) 255 && b[1] == (byte) 216 && b[2] == (byte) 255)
                || (b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8')
                || (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
                    && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P');
    }

    public static FetchPayload fetchImage(String url, int seconds, String label, int limit) {
        if (!url.startsWith(PREFIX)) return MediaFetchSupport.fetch(url, seconds, label, limit);
        String path = url.substring(PREFIX.length());
        // Only mirror unqualified image paths in the original repository. Never forward
        // parameters, media from chat or a URL supplied by the sender to another host.
        if (path.isBlank() || path.startsWith("/") || path.contains("..") || path.contains("%")
                || path.contains("\\") || path.contains("#") || path.contains("?")
                || path.codePoints().anyMatch(Character::isISOControl)) {
            return MediaFetchSupport.fetch(url, seconds, label, limit);
        }
        try {
            String encoded = new URI(null, null, "/" + path, null).toASCIIString().substring(1);
            String pages = PREFIX + encoded;
            String raw = RAW + "image/" + encoded;
            boolean rawFirst = preferRaw;
            FetchPayload first = MediaFetchSupport.fetch(rawFirst ? raw : pages, Math.min(seconds, 5), label, limit);
            if (validImage(first)) return first;
            FetchPayload next = MediaFetchSupport.fetch(rawFirst ? pages : raw, Math.min(seconds, 8), label, limit);
            return validImage(next) ? next : null;
        } catch (URISyntaxException invalid) {
            return null;
        }
    }
}
