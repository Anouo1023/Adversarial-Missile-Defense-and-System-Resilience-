# Radar display (v19) - NATS version

Processing sketch that shows the Arduino radars on one world map. Radar readings
arrive over NATS (published by the Raspberry Pis) instead of a local COM port,
so no COM port setting is needed. Every radar that publishes on `radar.<name>.raw`
appears automatically, each with its own color.

Nothing is saved between runs: the map starts empty and a radar appears when its data
arrives. A radar that sends nothing for 5 seconds is taken off the map together with its echoes.

## Run

1. Make sure the NATS server on this laptop is running and the Raspberry Pi
   forwarders are publishing `radar.<name>.raw`.
2. Install Processing 3.3.7 (it is not part of this repository). Open it, choose File > Open and select
   `radar_display_v19\radar_display_v19.pde`.
3. Press Ctrl+R (Run).

The NATS client library is `code\jnats-2.27.0.jar`; Processing loads it
automatically.

## Radar positions from the coverage plan

The sketch also subscribes to `coverage.plan.result`, which the C# coverage monitor
(`RadarCoverageMonitor`) publishes. Radars are drawn at the poses of the newest plan and glide
there (about 1.5 cm per frame, marked `MOVING` in the list under the map), as if they had arrived at once.
Older echoes of a moved radar are cleared. A radar the plan does not mention keeps the pose its Pi reports.
The status line shows the plan version, its source (algorithm or LLM) and the estimated coverage.

The sketch only draws; it does not move any motor. The Pi still reports the pose from its own service
file, so after a radar is really moved, change `RADAR_X` / `RADAR_Y` there and restart the forwarder.

## Configuration

Defaults: `nats://192.168.50.138:4222`, subject `radar.*.raw` (all radars).
Override with the environment variables `NATS_URL` and `NATS_SUBJECT`.

The token is read from `NATS_TOKEN`, or, if not set, from the local NATS server
config (`%LOCALAPPDATA%\Programs\nats-server\nats.conf`). It is never stored in
the sketch.

## Data format

Each message is `radarX,radarY,radarTheta,angle,distance,isObject,scanStep`
(for example `0,0,90,97,68,1,8`). `radarX` and `radarY` are the radar's
position in cm (may be negative) and `radarTheta` is the direction the radar
faces, 0-180 degrees counter-clockwise from the +X axis (its 90 degree scan
angle points that way).
The Raspberry Pi forwarder adds these three leading fields from its service
settings (`RADAR_X`, `RADAR_Y`, `RADAR_THETA`); the Arduino still sends only the
last four.
Lines with the wrong field count, non-numeric fields, a radarTheta or angle
outside 0-180, or a non-positive distance are ignored.

## World map

The map is in cm with the origin (0,0) at the bottom center, X from -150 to
+150 (right is positive) and Y from 0 to 150 (up is positive), with a grid every
50 cm (`GRID_CM`). To change the range, edit `WORLD_X_MIN`, `WORLD_X_MAX` and `WORLD_Y_MAX`
at the top of the sketch; the map is scaled to fit the window. A scan angle `a` of a radar at (X, Y) with heading
Theta points in world direction `Theta + a - 90` degrees, so with Theta=90 the
radar faces +Y and sweeps the area in front of it. Each radar is drawn at its
(X, Y) with its 40/80/120 cm range arcs and a scan line with a fading trail.

Echo rules match the Arduino's small screen: echoes closer than 100 cm are red
dots at their real position; anything farther (including timeouts) is a yellow
dot at 116 cm. Each echo stays on screen until the same angle is scanned again, or
until the radar reports a different position or Theta (its old echoes are then cleared).
Echoes outside the map are not drawn.

## Window size

The window is 1920x1200 (`size(1920, 1200)` in `setup()`). Reduce both numbers
if it does not fit the screen.

The top-left status line shows the connection state, the number of radars and the latest plan. The
lines under the map list each radar's position, Theta, latest angle, distance and
scan step, and show "NO SIGNAL" when no valid message arrived for 2 seconds.
