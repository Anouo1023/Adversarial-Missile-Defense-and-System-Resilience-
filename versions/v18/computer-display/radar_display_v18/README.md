# Radar display (v18) - NATS version

Processing sketch that shows the Arduino radars on one world map. Radar readings
arrive over NATS (published by the Raspberry Pis) instead of a local COM port,
so no COM port setting is needed. Every radar that publishes on `radar.<name>.raw`
appears automatically, each with its own color.

## Run

1. Make sure the NATS server on this laptop is running and the Raspberry Pi
   forwarder is publishing `radar.pi1.raw`.
2. Open `processing_screen_v18\processing.exe`, choose File > Open, and select
   `processing_screen_v18\radar_display_v18\radar_display_v18.pde`.
3. Press Ctrl+R (Run).

The NATS client library is `code\jnats-2.27.0.jar`; Processing loads it
automatically.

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
at the top of the sketch (and `GRID_CM` so the grid still passes through 0); the map is scaled to fit the window. A scan angle `a` of a radar at (X, Y) with heading
Theta points in world direction `Theta + a - 90` degrees, so with Theta=90 the
radar faces +Y and sweeps the area in front of it. Each radar is drawn at its
(X, Y) with its 40/80/120 cm range arcs and a scan line with a fading trail.

Echo rules match the Arduino's small screen: echoes closer than 100 cm are red
dots at their real position; anything farther (including timeouts) is a yellow
dot at 116 cm. Each echo stays on screen until the same angle is scanned again, or
until the radar reports a different position or Theta (its old echoes are then cleared).
Echoes outside the map are not drawn.

## Afterimage cache

The display saves every radar's last position, scan trail and echoes to
`radar_echo_cache.csv` in the sketch folder (about every 2 seconds while data
arrives, and on exit). When the sketch starts it loads this file, so a radar
that is switched off still shows its last afterimage, marked `NO SIGNAL`, until
new data for the same radar arrives and overwrites it angle by angle. Delete
`radar_echo_cache.csv` to clear all saved afterimages.

## Window size

The window is 1920x1200 (`size(1920, 1200)` in `setup()`). Reduce both numbers
if it does not fit the screen.

The top-left status line shows the connection state and the number of radars. The
lines under the map list each radar's position, Theta, latest angle, distance and
scan step, and show "NO SIGNAL" when no valid message arrived for 2 seconds.
