# Raspberry Pi forwarder (v18)

Runs on the Raspberry Pi. It reads the Arduino radar lines from the serial port
(9600 baud) and publishes them to NATS on `radar.pi1.raw`, with the radar's
position and heading added in front of each line:

`radarX,radarY,radarTheta,angle,distance,isObject,scanStep`
(for example `0,0,90,97,68,1,8`)

These are the files that are deployed and running on Raspberry Pi 1
(`Oscar@192.168.50.68`).

| File | Location on the Pi |
|---|---|
| `radar_forwarder.py` | `/home/Oscar/radar-nats-forwarder/radar_forwarder.py` |
| `radar-nats-forwarder.service` | `/etc/systemd/system/radar-nats-forwarder.service` |

The NATS token is not stored here. It is read on the Pi from
`/home/Oscar/radar-nats-forwarder/token`.

## Radar position settings

Set in `radar-nats-forwarder.service`:

- `RADAR_X`, `RADAR_Y`: radar position in cm (may be negative).
- `RADAR_THETA`: direction the radar faces, 0-180 degrees counter-clockwise from
  the +X axis (its 90 degree scan angle points that way).

Current values for Raspberry Pi 1: X=0, Y=0, Theta=90. The forwarder refuses to
start if `RADAR_THETA` is outside 0-180.

The world map is X -150..150, Y 0..150 cm and each radar covers a half disc of
about 100 cm radius, so the radars sit on the map edges facing into the map
(Y=0 with Theta=90 for the bottom edge, X=-150 with Theta=0 for the left edge).
For pi1, pi2 and pi4 this layout covers about 75% of the map (idealized 100 cm
detection radius, 5 cm grid estimate).

## Apply a change on the Pi

After editing the service file (or the script), copy it to the Pi and run:

```
sudo systemctl daemon-reload
sudo systemctl restart radar-nats-forwarder
journalctl -u radar-nats-forwarder -n 5 --no-pager
```

The log should show `Radar pose prefix: 0,0,90`. For another Raspberry Pi, use
its own position values and change `SUBJECT` and the connection `name` in
`radar_forwarder.py` (for example `radar.pi2.raw` and `radar-pi2`).

Service files for the other Raspberry Pis (same `radar_forwarder.py`, only
`SUBJECT` and `name` changed; each Pi keeps its own `token` file):

| Pi | File | Login | Topic | X, Y, Theta |
|---|---|---|---|---|
| 2 | `radar-nats-forwarder-pi2.service` | `Oscar-2@192.168.50.45` | `radar.pi2.raw` | 100, 0, 90 |
| 3 | `radar-nats-forwarder-pi3.service` | `oscar-3@192.168.50.152` | `radar.pi3.raw` | 250, 150, 180 (not used in v18) |
| 4 | `radar-nats-forwarder-pi4.service` | `oscar-4@192.168.50.218` | `radar.pi4.raw` | -150, 95, 0 |

Pi 3 is not part of the v18 layout: its v17 position (250, 150) is outside the
-150..150 x 0..150 map, so set `RADAR_X`, `RADAR_Y` and `RADAR_THETA` in
`radar-nats-forwarder-pi3.service` before using it.

Each one is installed on its Pi as `/etc/systemd/system/radar-nats-forwarder.service`
and the script and token live in `/home/<user>/radar-nats-forwarder/`.
