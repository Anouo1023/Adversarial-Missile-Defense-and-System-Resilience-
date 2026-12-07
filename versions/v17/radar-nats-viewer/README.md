# Radar NATS Viewer (v17)

This version subscribes to Arduino radar readings published by Raspberry Pi 1
and displays them in the console. It does not open the launcher USB device or
send aim/fire commands.

## Run on the laptop hosting NATS

Requires the .NET 8 SDK and a running NATS server.

In Visual Studio, open `RadarNatsViewer.csproj` and press Ctrl+F5. If the
`NATS_TOKEN` environment variable is not set, the viewer reads the token from
the local NATS server configuration automatically.

Alternatively, in PowerShell, load the token, run the viewer, and then clear the
environment variable:

```powershell
$configPath = Join-Path $env:LOCALAPPDATA 'Programs\nats-server\nats.conf'
$match = Select-String -Path $configPath -Pattern 'token:\s*"([^"]+)"'
$env:NATS_TOKEN = $match.Matches[0].Groups[1].Value
dotnet run --project .\RadarNatsViewer.csproj
Remove-Item Env:NATS_TOKEN
```

By default, the viewer connects to `nats://192.168.50.138:4222` and subscribes
to `radar.pi1.raw`. These can be overridden with `NATS_URL` and `NATS_SUBJECT`.
Press Ctrl+C to stop the viewer.

The receiver displays valid seven-field radar lines
(`radarX,radarY,radarTheta,angle,distance,isObject,scanStep`) as the radar
position (cm), heading, angle, distance, object-detected flag, and scan step.
Invalid lines are shown with an `invalid` marker instead of being interpreted.
