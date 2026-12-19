# Raspberry Pi forwarder (v19)

Runs on the Raspberry Pi. It reads the Arduino radar lines from the serial port
(9600 baud) and publishes them to NATS on `radar.<RADAR_ID>.raw` (for example
`radar.pi1.raw`), with the radar's position and heading added in front of each line:

`radarX,radarY,radarTheta,angle,distance,isObject,scanStep`
(for example `0,0,90,97,68,1,8`)

The same `radar_forwarder.py` runs on every Pi; only its service file differs.
`RADAR_ID` (1-32 characters of `a-z`, `0-9`, `_`, `-`) sets the NATS subject and
the NATS connection name. The forwarder refuses to start if it is missing or invalid.

| Pi | Service file | Login | RADAR_ID | X, Y, Theta |
|---|---|---|---|---|
| 1 | `radar-nats-forwarder.service` | `Oscar@192.168.50.68` | `pi1` | 0, 0, 90 |
| 2 | `radar-nats-forwarder-pi2.service` | `Oscar-2@192.168.50.45` | `pi2` | 100, 0, 90 |
| 3 | `radar-nats-forwarder-pi3.service` | `oscar-3@192.168.50.152` | `pi3` | 150, 95, 180 |
| 4 | `radar-nats-forwarder-pi4.service` | `oscar-4@192.168.50.218` | `pi4` | -150, 95, 0 |

Each is installed on its Pi as `/etc/systemd/system/radar-nats-forwarder.service`;
the script and token live in `/home/<user>/radar-nats-forwarder/`.

The NATS token is not stored here. It is read on each Pi from
`/home/<user>/radar-nats-forwarder/token`.

## Radar position settings

Set in `radar-nats-forwarder.service`:

- `RADAR_X`, `RADAR_Y`: radar position in cm (may be negative).
- `RADAR_THETA`: direction the radar faces, 0-180 degrees counter-clockwise from
  the +X axis (its 90 degree scan angle points that way).

Layout: map X -150..150, Y 0..150 cm. Each Pi keeps its own `token` file. The
table gives the desired physical radar position and heading:

| Radar | X | Y | Theta | Notes |
|---|---|---|---|---|
| pi1 | 0 | 0 | 90 | bottom edge, faces +Y |
| pi2 | 100 | 0 | 90 | bottom edge, faces +Y |
| pi3 | 150 | 95 | 180 | right edge, faces -X |
| pi4 | -150 | 95 | 0 | left edge, faces +X |

With an idealized 100 cm detection radius, a 5 cm grid estimate gives approximately
75% coverage. Actual coverage depends on the sensors, obstacles and placement.

The forwarder refuses to start if `RADAR_THETA` is outside 0-180.

## Apply a change on the Pi

After editing the service file (or the script), copy it to the Pi and run:

```
sudo systemctl daemon-reload
sudo systemctl restart radar-nats-forwarder
journalctl -u radar-nats-forwarder -n 5 --no-pager
```

The log should show `Radar id: pi1; subject: radar.pi1.raw` and
`Radar pose prefix: 0,0,90` (for pi1). For another Raspberry Pi, use its own
service file from the table; the script needs no change.
