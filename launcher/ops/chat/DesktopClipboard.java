package mc.chatstartup;

import net.fabricmc.api.EnvType;
import net.fabricmc.loader.api.FabricLoader;
import net.fabricmc.loader.api.entrypoint.PreLaunchEntrypoint;

/** Cache the launcher desktop mode before the game main class sets headless=true. */
public final class DesktopClipboard implements PreLaunchEntrypoint {
    @Override public void onPreLaunch() {
        if (FabricLoader.getInstance().getEnvironmentType() == EnvType.CLIENT
                && "false".equals(System.getProperty("java.awt.headless"))) {
            java.awt.GraphicsEnvironment.isHeadless();
        }
    }
}
