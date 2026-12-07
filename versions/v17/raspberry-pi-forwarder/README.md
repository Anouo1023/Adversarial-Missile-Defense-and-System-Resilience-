# Raspberry Pi forwarder (v17)

Runs on the Raspberry Pi. It reads the Arduino radar lines from the serial port
(9600 baud) and publishes them to NATS on `radar.pi1.raw`, with the radar's
position and heading added in front of each line:

`radarX,radarY,radarTheta,angle,distance,isObject,scanStep`
(for example `-200,0,90,97,68,1,8`)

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

Current values for Raspberry Pi 1: X=-200, Y=0, Theta=90. The forwarder refuses to
start if `RADAR_THETA` is outside 0-180.

## Apply a change on the Pi

After editing the service file (or the script), copy it to the Pi and run:

```
sudo systemctl daemon-reload
sudo systemctl restart radar-nats-forwarder
journalctl -u radar-nats-forwarder -n 5 --no-pager
```

The log should show `Radar pose prefix: -200,0,90`. For another Raspberry Pi, use
its own position values and change `SUBJECT` and the connection `name` in
`radar_forwarder.py` (for example `radar.pi2.raw` and `radar-pi2`).
