import io.nats.client.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.nio.file.StandardCopyOption;
import java.time.Duration;
import java.util.concurrent.ConcurrentSkipListMap;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

// Radar display fed by NATS instead of a local serial port. All radars are drawn on one world map.
// Message on radar.<name>.raw: radarX,radarY,radarTheta,angle,distance,isObject,scanStep
// (e.g. 0,0,90,97,68,1,8). radarX/radarY are in cm (may be negative). radarTheta (0-180 deg,
// counter-clockwise from +X) is the direction the radar faces, i.e. its 90 deg scan angle.
final String DEFAULT_NATS_URL = "nats://192.168.50.138:4222";
final String DEFAULT_SUBJECT = "radar.*.raw";
final int NO_SIGNAL_MS = 2000;

// World map in cm: origin (0,0) at the bottom centre, X to the right, Y up.
final float WORLD_X_MIN = -150;
final float WORLD_X_MAX = 150;
final float WORLD_Y_MAX = 150;
final int GRID_CM = 50;
final float MAP_TOP_PX = 80;
final float MAP_BOTTOM_RESERVE_PX = 260;  // axis labels and the radar info lines under the map

// Same echo rules as the Arduino's small screen: 0-120 cm, rings at 40/80/120 cm,
// red echo below 100 cm, yellow marker at 116 cm for anything farther.
final int RANGE_CM = 120;
final int OBJECT_RANGE_CM = 100;
final int EDGE_CM = 116;
final int TRAIL_LENGTH = 12;
final int[] PALETTE = {0xFF62F51F, 0xFF1EC8FF, 0xFFFFA01E, 0xFFE060FF};

// The last echoes of every radar are saved here (in the sketch folder) and reloaded at startup,
// so the afterimage of a radar that is switched off stays on the map.
final String CACHE_FILE = "radar_echo_cache.csv";
final int CACHE_SAVE_MS = 2000;
volatile boolean cacheDirty = false;
int lastCacheSaveMs = 0;

class Radar {
    String name;
    int colorIndex;
    int col;
    volatile int x, y, theta, angle, distance, scanStep;
    volatile long lastMessageMs = -1;
    // Echoes are stored in world coordinates and stay until the same angle is scanned again.
    float[] echoX = new float[181];
    float[] echoY = new float[181];
    boolean[] echoSet = new boolean[181];
    boolean[] echoNear = new boolean[181];
    int[] trail = new int[TRAIL_LENGTH];
    volatile int trailCount = 0;

    Radar(String name, int colorIndex) {
        this.name = name;
        this.colorIndex = colorIndex;
        this.col = PALETTE[colorIndex];
    }

    void update(int x, int y, int theta, int angle, int distance, int scanStep) {
        // Echoes are in world coordinates, so they are stale if the radar was moved or turned.
        if (this.x != x || this.y != y || this.theta != theta) {
            java.util.Arrays.fill(echoSet, false);
            trailCount = 0;
        }
        this.x = x;
        this.y = y;
        this.theta = theta;
        this.angle = angle;
        this.distance = distance;
        this.scanStep = scanStep;

        float phi = radians(theta + angle - 90);
        boolean near = distance < OBJECT_RANGE_CM;
        float r = near ? distance : EDGE_CM;
        echoX[angle] = x + r * cos(phi);
        echoY[angle] = y + r * sin(phi);
        echoNear[angle] = near;
        echoSet[angle] = true;

        for (int i = trail.length - 1; i > 0; i--) {
            trail[i] = trail[i - 1];
        }
        trail[0] = angle;
        if (trailCount < trail.length) {
            trailCount++;
        }
        lastMessageMs = millis();
        cacheDirty = true;
    }
}

final ConcurrentSkipListMap<String, Radar> radars = new ConcurrentSkipListMap<String, Radar>();

PFont orcFont;
volatile String natsStatus = "Connecting...";

Connection natsConnection;
volatile boolean closing = false;

void setup() {
    size(1920, 1200);
    smooth();
    orcFont = loadFont("OCRAExtended-30.vlw");
    loadCache();
    thread("connectNats");
}

void draw()
{
    background(0);
    textFont(orcFont);

    DrawMapGrid();
    for (Radar radar : radars.values()) {
        DrawRadar(radar);
    }
    DrawRadarInfo();
    DrawStatus();
    if (cacheDirty && millis() - lastCacheSaveMs >= CACHE_SAVE_MS) {
        saveCache();
    }
}

// Restores radars and their afterimage from the last run; they show NO SIGNAL until live data arrives.
void loadCache()
{
    String path = sketchPath(CACHE_FILE);
    if (!new File(path).exists()) {
        return;
    }
    String[] lines = loadStrings(path);
    if (lines == null) {
        return;
    }
    for (String line : lines) {
        String[] f = split(line, ',');
        try {
            if (f[0].equals("R") && f.length == 9) {
                Radar r = new Radar(f[1], Integer.parseInt(f[2]) % PALETTE.length);
                r.x = Integer.parseInt(f[3]);
                r.y = Integer.parseInt(f[4]);
                r.theta = Integer.parseInt(f[5]);
                r.angle = Integer.parseInt(f[6]);
                r.distance = Integer.parseInt(f[7]);
                r.scanStep = Integer.parseInt(f[8]);
                radars.put(r.name, r);
            } else if (f[0].equals("E") && f.length == 6) {
                Radar r = radars.get(f[1]);
                int a = Integer.parseInt(f[2]);
                if (r != null && a >= 0 && a <= 180) {
                    r.echoX[a] = Float.parseFloat(f[3]);
                    r.echoY[a] = Float.parseFloat(f[4]);
                    r.echoNear[a] = f[5].equals("1");
                    r.echoSet[a] = true;
                }
            } else if (f[0].equals("T") && f.length >= 2) {
                Radar r = radars.get(f[1]);
                if (r != null) {
                    int n = min(f.length - 2, TRAIL_LENGTH);
                    for (int i = 0; i < n; i++) {
                        r.trail[i] = constrain(Integer.parseInt(f[2 + i]), 0, 180);
                    }
                    r.trailCount = n;
                }
            }
        } catch (NumberFormatException e) {
            // Skip damaged cache lines.
        }
    }
}

void saveCache()
{
    cacheDirty = false;
    lastCacheSaveMs = millis();
    ArrayList<String> lines = new ArrayList<String>();
    for (Radar r : radars.values()) {
        lines.add("R," + r.name + "," + r.colorIndex + "," + r.x + "," + r.y + "," + r.theta
            + "," + r.angle + "," + r.distance + "," + r.scanStep);
        for (int a = 0; a <= 180; a++) {
            if (r.echoSet[a]) {
                lines.add("E," + r.name + "," + a + "," + r.echoX[a] + "," + r.echoY[a] + ","
                    + (r.echoNear[a] ? 1 : 0));
            }
        }
        StringBuilder trailLine = new StringBuilder("T," + r.name);
        for (int i = 0; i < r.trailCount; i++) {
            trailLine.append(",").append(r.trail[i]);
        }
        lines.add(trailLine.toString());
    }
    try {
        // Write a temp file first so a crash never leaves a half-written cache.
        Path file = Paths.get(sketchPath(CACHE_FILE));
        Path temp = Paths.get(sketchPath(CACHE_FILE + ".tmp"));
        Files.write(temp, lines, StandardCharsets.UTF_8);
        Files.move(temp, file, StandardCopyOption.REPLACE_EXISTING);
    } catch (Exception e) {
        println("Could not save radar cache: " + e.getMessage());
    }
}

// Runs on its own thread (started by setup) so the window never blocks on the network.
void connectNats()
{
    String url = getenvOr("NATS_URL", DEFAULT_NATS_URL);
    final String subject = getenvOr("NATS_SUBJECT", DEFAULT_SUBJECT);
    String token = getenvOr("NATS_TOKEN", null);
    if (token == null) {
        token = readTokenFromLocalServerConfig();
    }
    if (token == null) {
        natsStatus = "Missing NATS token (set NATS_TOKEN)";
        return;
    }

    Options options = new Options.Builder()
        .server(url)
        .token(token.toCharArray())
        .connectionName("radar-display-v18")
        .maxReconnects(-1)
        .reconnectWait(Duration.ofSeconds(2))
        .connectionListener(new ConnectionListener() {
            public void connectionEvent(Connection conn, Events type) {
                if (type == Events.CONNECTED || type == Events.RECONNECTED) {
                    natsStatus = "NATS connected: " + subject;
                } else if (type == Events.DISCONNECTED) {
                    natsStatus = "NATS disconnected, reconnecting...";
                } else if (type == Events.CLOSED) {
                    natsStatus = "NATS closed";
                }
            }
        })
        .build();

    while (!closing) {
        try {
            natsConnection = Nats.connect(options);
            Dispatcher dispatcher = natsConnection.createDispatcher(new MessageHandler() {
                public void onMessage(Message message) {
                    handleRadarMessage(message.getSubject(), message.getData());
                }
            });
            dispatcher.subscribe(subject);
            natsStatus = "NATS connected: " + subject;
            return;
        } catch (Exception e) {
            natsStatus = "NATS connect failed, retrying: " + e.getMessage();
            delay(2000);
        }
    }
}

void handleRadarMessage(String subject, byte[] payload)
{
    if (payload == null) {
        return;
    }
    String[] fields = new String(payload, StandardCharsets.UTF_8).trim().split(",");
    if (fields.length != 7) {
        return;
    }
    try {
        int radarX = Integer.parseInt(fields[0].trim());
        int radarY = Integer.parseInt(fields[1].trim());
        int radarTheta = Integer.parseInt(fields[2].trim());
        int angle = Integer.parseInt(fields[3].trim());
        int distance = Integer.parseInt(fields[4].trim());
        Integer.parseInt(fields[5].trim());
        int scanStep = Integer.parseInt(fields[6].trim());
        if (radarTheta < 0 || radarTheta > 180 || angle < 0 || angle > 180 || distance <= 0) {
            return;
        }

        String name = radarName(subject);
        Radar radar = radars.get(name);
        if (radar == null) {
            radar = new Radar(name, radars.size() % PALETTE.length);
            radars.put(name, radar);
        }
        radar.update(radarX, radarY, radarTheta, angle, distance, scanStep);
    } catch (NumberFormatException e) {
        // Ignore malformed lines.
    }
}

// "radar.pi1.raw" -> "pi1"
String radarName(String subject)
{
    String[] tokens = subject.split("\\.");
    return tokens.length >= 3 ? tokens[1] : subject;
}

String getenvOr(String name, String fallback)
{
    String value = System.getenv(name);
    return (value == null || value.trim().isEmpty()) ? fallback : value.trim();
}

// Same approach as the C# viewer: the token stays in the NATS server config on this laptop.
String readTokenFromLocalServerConfig()
{
    String localAppData = System.getenv("LOCALAPPDATA");
    if (localAppData == null) {
        return null;
    }
    try {
        String config = new String(
            Files.readAllBytes(Paths.get(localAppData, "Programs", "nats-server", "nats.conf")),
            StandardCharsets.UTF_8);
        Matcher match = Pattern.compile("token:\\s*\"([^\"]+)\"").matcher(config);
        return match.find() ? match.group(1) : null;
    } catch (Exception e) {
        return null;
    }
}

void dispose()
{
    closing = true;
    if (cacheDirty) {
        saveCache();
    }
    try {
        if (natsConnection != null) {
            natsConnection.close();
        }
    } catch (Exception e) {
        // Closing on exit; nothing to recover.
    }
    super.dispose();
}

// Pixels per cm: the whole world range must fit the window width and the height above the info area.
float PxPerCm()
{
    float byWidth = (0.92 * width) / (WORLD_X_MAX - WORLD_X_MIN);
    float byHeight = (height - MAP_TOP_PX - MAP_BOTTOM_RESERVE_PX) / WORLD_Y_MAX;
    return min(byWidth, byHeight);
}
float MapX(float cm)
{
    return width / 2.0 + (cm - (WORLD_X_MIN + WORLD_X_MAX) / 2) * PxPerCm();
}
float MapY(float cm)
{
    return MAP_TOP_PX + (WORLD_Y_MAX - cm) * PxPerCm();
}

void DrawMapGrid()
{
    float left = MapX(WORLD_X_MIN);
    float right = MapX(WORLD_X_MAX);
    float top = MapY(WORLD_Y_MAX);
    float bottom = MapY(0);

    strokeWeight(1);
    stroke(0, 70, 15);
    for (int gx = (int) WORLD_X_MIN; gx <= WORLD_X_MAX; gx += GRID_CM) {
        line(MapX(gx), top, MapX(gx), bottom);
    }
    for (int gy = 0; gy <= WORLD_Y_MAX; gy += GRID_CM) {
        line(left, MapY(gy), right, MapY(gy));
    }

    // Axes through the origin (0,0) and the map border.
    strokeWeight(2);
    stroke(98, 245, 31);
    line(MapX(0), top, MapX(0), bottom);
    line(left, bottom, right, bottom);
    noFill();
    rect(left, top, right - left, bottom - top);

    fill(98, 245, 31);
    textSize(18);
    for (int gx = (int) WORLD_X_MIN; gx <= WORLD_X_MAX; gx += GRID_CM) {
        text(str(gx), MapX(gx) - 14, bottom + 22);
    }
    for (int gy = 0; gy <= WORLD_Y_MAX; gy += GRID_CM) {
        text(str(gy), left - 48, MapY(gy) + 6);
    }
    text("X (cm)", right - 60, bottom + 44);
    text("Y (cm)", MapX(0) + 8, top + 20);
}

void DrawRadar(Radar r)
{
    float s = PxPerCm();
    float cx = MapX(r.x);
    float cy = MapY(r.y);
    float heading = radians(r.theta);

    // The sweep covers heading-90 .. heading+90 degrees; screen Y is flipped.
    noFill();
    strokeWeight(1);
    stroke(r.col, 120);
    for (int ring = RANGE_CM / 3; ring <= RANGE_CM; ring += RANGE_CM / 3) {
        arc(cx, cy, 2 * ring * s, 2 * ring * s, -(heading + HALF_PI), -(heading - HALF_PI));
    }
    for (int side = -1; side <= 1; side += 2) {
        float edge = heading + side * HALF_PI;
        line(cx, cy, cx + RANGE_CM * s * cos(edge), cy - RANGE_CM * s * sin(edge));
    }

    // Scan line with a fading trail of the most recent angles.
    for (int i = r.trailCount - 1; i >= 0; i--) {
        float phi = radians(r.theta + r.trail[i] - 90);
        stroke(r.col, map(i, 0, TRAIL_LENGTH, 255, 20));
        strokeWeight(i == 0 ? 4 : 3);
        line(cx, cy, cx + RANGE_CM * s * cos(phi), cy - RANGE_CM * s * sin(phi));
    }

    // Echoes stay until the same angle is scanned again, like the small screen.
    noStroke();
    for (int a = 0; a <= 180; a++) {
        if (!r.echoSet[a] || r.echoX[a] < WORLD_X_MIN || r.echoX[a] > WORLD_X_MAX
            || r.echoY[a] < 0 || r.echoY[a] > WORLD_Y_MAX) {
            continue;
        }
        fill(r.echoNear[a] ? color(255, 10, 10) : color(255, 255, 0));
        ellipse(MapX(r.echoX[a]), MapY(r.echoY[a]), 10, 10);
    }

    fill(r.col);
    ellipse(cx, cy, 16, 16);
    textSize(22);
    text(r.name, cx + 12, cy - 12);
}

void DrawRadarInfo()
{
    float y = MapY(0) + 85;
    textSize(26);
    for (Radar r : radars.values()) {
        boolean noSignal = r.lastMessageMs < 0 || millis() - r.lastMessageMs > NO_SIGNAL_MS;
        fill(noSignal ? color(255, 160, 0) : r.col);
        text(r.name + "  position (" + r.x + ", " + r.y + ") cm  Theta " + r.theta
            + " deg  angle " + r.angle + " deg  distance " + r.distance + " cm  scanStep "
            + r.scanStep + (noSignal ? "  NO SIGNAL" : ""), 80, y);
        y += 36;
    }
}

void DrawStatus()
{
    noStroke();
    fill(0);
    rect(0, 0, 0.7 * width, 50);
    textSize(25);
    fill(98, 245, 31);
    text(natsStatus + "  |  radars: " + radars.size(), 20, 35);
}
