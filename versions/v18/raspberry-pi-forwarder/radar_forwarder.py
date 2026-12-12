import asyncio
import logging
import os
from pathlib import Path

import nats
import serial

DEVICE = "/dev/serial/by-id/usb-1a86_USB_Serial-if00-port0"
SERVER = "nats://192.168.50.138:4222"
SUBJECT = "radar.pi1.raw"
MAX_LINE_LENGTH = 1024


def load_radar_pose():
    """Radar position (cm, may be negative) and heading (0-180 deg) from the environment."""
    x = int(os.environ["RADAR_X"])
    y = int(os.environ["RADAR_Y"])
    theta = int(os.environ["RADAR_THETA"])
    if not 0 <= theta <= 180:
        raise ValueError("RADAR_THETA must be between 0 and 180")
    return f"{x},{y},{theta},".encode("ascii")


async def main():
    pose_prefix = load_radar_pose()
    logging.info("Radar pose prefix: %s", pose_prefix.decode("ascii").rstrip(","))
    token = Path.home().joinpath("radar-nats-forwarder", "token").read_text(
        encoding="ascii"
    ).strip()
    if not token:
        raise ValueError("NATS token file is empty")

    async def disconnected():
        logging.warning("NATS disconnected; readings will be dropped")

    async def reconnected():
        logging.info("NATS reconnected")

    async def error(error):
        logging.error("NATS error: %s", error)

    client = await nats.connect(
        servers=[SERVER],
        token=token,
        name="radar-pi1",
        disconnected_cb=disconnected,
        reconnected_cb=reconnected,
        error_cb=error,
        max_reconnect_attempts=-1,
        reconnect_time_wait=2,
    )
    logging.info("Connected to NATS; opening serial device %s", DEVICE)
    try:
        with serial.Serial(DEVICE, 9600, timeout=1, exclusive=True) as port:
            buffer = b""
            dropping = False
            logging.info("Serial device opened at 9600 baud")
            while True:
                data = await asyncio.to_thread(port.read_until, b"\n", MAX_LINE_LENGTH)
                if not data:
                    continue
                if dropping:
                    if data.endswith(b"\n"):
                        dropping = False
                    continue
                buffer += data
                if len(buffer) > MAX_LINE_LENGTH:
                    logging.warning("Discarding oversized serial line")
                    dropping = not data.endswith(b"\n")
                    buffer = b""
                    continue
                if not buffer.endswith(b"\n"):
                    continue
                line = buffer.rstrip(b"\r\n")
                buffer = b""
                if not line:
                    continue
                if not client.is_connected:
                    continue
                await client.publish(SUBJECT, pose_prefix + line)
    finally:
        await client.close()


if __name__ == "__main__":
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s %(levelname)s %(message)s",
    )
    try:
        asyncio.run(main())
    except Exception:
        logging.exception("Forwarder stopped; systemd will retry")
        raise
