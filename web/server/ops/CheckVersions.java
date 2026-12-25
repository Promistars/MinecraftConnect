import java.io.*;
import java.nio.charset.StandardCharsets;
import net.fabricmc.loader.api.Version;
import net.fabricmc.loader.api.metadata.version.VersionPredicate;

// Only the pinned Fabric Loader is on the classpath. Inputs are version strings.
public final class CheckVersions {
    public static void main(String[] args) throws IOException {
        var reader = new BufferedReader(new InputStreamReader(System.in,StandardCharsets.UTF_8));
        String line;
        while ((line=reader.readLine())!=null) {
            String[] pair=line.split("\\t",-1);
            try {
                System.out.println(VersionPredicate.parse(pair[1]).test(Version.parse(pair[0]))?"Y":"N");
            } catch(Exception e) {System.out.println("E");}
        }
    }
}
