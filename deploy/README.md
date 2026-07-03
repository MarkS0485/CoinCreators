# Foundry deploy

Two artifacts bring a box up:

| File | What it does |
|------|--------------|
| `server-setup.sh` | Idempotent, distro-aware provisioner for a **coin-build node**: host toolchain (cmake/g++/make/mingw-w64-posix), docker, and the `coin-build:focal2` autotools image (Ubuntu 20.04 = boost1.71 / OpenSSL1.1 / BDB5.3) built from an embedded Dockerfile. Waits out the first-boot `unattended-upgrades` apt lock. Flags: `--no-image`, `--image-only`, `--rebuild-image`, `--user NAME`. |
| `cloud-init.yaml` | `#cloud-config` user-data that brings a **fresh Ubuntu VM** to a running Foundry: installs the .NET 10 SDK, runs `server-setup.sh`, clones + `dotnet publish` (self-contained) the app, writes the systemd unit + `foundry.env`, and starts the `foundry` service. Also the clean recovery path after a spot reclaim  -  relaunch a VM with it. |

## One-box (manual)
```bash
sudo bash server-setup.sh          # toolchain + coin-build:focal2 image
# then publish + scp the app, install foundry.service + foundry.env, systemctl start foundry
```

## Cloud-init (one-shot)
Paste `cloud-init.yaml` as the VM's user-data. **Before it works**, replace every `__REPLACE__` in the `foundry.env` block with real values (GH token for the private clone, Discord bot token + OAuth secret, Slack token, Hyperstack key, SMTP password)  -  or inject them via your provider's secret mechanism. The DB lives at `/home/ubuntu/foundry/data/foundry.db` (outside the app dir, survives redeploys).

## Notes
- Put a TLS reverse proxy (nginx/caddy) in front of Kestrel (`ASPNETCORE_URLS=http://0.0.0.0:5000`), terminating `https://coincreators.co.uk`.
- Long build runs (the 22-coin census) take hours on one 4-core box  -  use an **on-demand** instance, not spot, so a reclaim can't wipe an in-flight run.
- `foundry-deploy.sh` (written to the box by cloud-init) is re-runnable for upgrades: it pulls, republishes, preserves `App_Data/_bases`, and restarts.
