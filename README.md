![Odysseus Quick Installer](assets/banner.png)

> **Not associated with PewDiePie.** This is an independent, unofficial project. PewDiePie did not make, review, sponsor or endorse it, and neither did the maintainers of [Odysseus](https://github.com/odysseus-dev/odysseus). Report problems with this app here, not to them.

An installer that makes Odysseus, the self-hosted AI workspace, easier to set up on Windows without Docker. It also adds a tray icon, a desktop widget and an Ajax model download, and works with an existing native or Docker installation.

## What it does

| Part | What it does |
|---|---|
| Installer | Sets up Odysseus without Docker; you review the list, press Install and watch the progress |
| Tray icon | Starts and stops the server and the model from next to the clock |
| Widget | Shows GPU, memory, CPU, temperature and reply speed; collapses when you want |
| Model window | Downloads Ajax 9B (GGUF) from Hugging Face and adds it to Odysseus, without Cookbook |
| Log window | Shows what the server and model report |
| Uninstaller | Removes everything in one run, or only the tray and widget |

<img src="assets/installer.png" alt="Installer window listing what gets installed" width="600">

<p>
<img src="assets/menu.png" alt="Tray menu" height="360">
<img src="assets/widget.png" alt="Desktop widget" height="360">
<img src="assets/widget-small.png" alt="Collapsed widget" height="90">
</p>
<p>
<img src="assets/model-setup.png" alt="Model setup window" width="380">
<img src="assets/settings.png" alt="Settings window" width="380">
<img src="assets/uninstall.png" alt="Uninstall choices" width="400">
</p>

We render these images from the app's code and fill them with sample values.

## What you need

- 64-bit Windows 10 or 11
- An NVIDIA GPU, if you want to see GPU, VRAM, temperature and power (the app asks `nvidia-smi`)
- `winget`, if you are installing Odysseus fresh

## Install

1. Download `Odysseus-Quick-Installer-<version>.exe` from this repository's Releases page. Do not use copies from other sites.
2. [Verify the file](#verify-the-installer).
3. Double-click it. Windows shows a warning because the file is not code-signed. After verifying, click **More info**, then **Run anyway**. Smart App Control can block the file with no such button.
4. Click **Next**, tick what you want, click **Install**, then **Finish**. A gauge icon appears next to the clock, sometimes under the small `^` arrow.

Setup checks for Odysseus before it adds anything. If you do not have it, choose **Install Odysseus**. An installer window lists Git, Python 3.12, Odysseus and its packages, marks what you already have, and installs the rest when you press **Install**. You type no commands. The tray, widget and shortcuts are added after that. If you cancel, they are not.

## Verify the installer

Run these in PowerShell, in the folder that holds the download.

**Checksum.** The result must match the line in the `.sha256` file on the same release. This detects a damaged or swapped file.

```powershell
Get-FileHash .\Odysseus-Quick-Installer-<version>.exe -Algorithm SHA256
```

**Build origin.** This record exists only for releases built while the repository is public. With [GitHub CLI](https://cli.github.com/manual/gh_attestation_verify) installed and signed in, this confirms that this repository's GitHub Actions workflow built the file:

```powershell
gh attestation verify .\Odysseus-Quick-Installer-<version>.exe --repo Pellizzaaro/Odysseus-Quick-Installer
```

**Virus scan.** Right-click the file and choose **Scan with Microsoft Defender**, or upload it to [VirusTotal](https://www.virustotal.com). Keep your antivirus on during setup.

These checks show where the file came from and whether known scanners flag it. They do not prove that the code has no faults. To judge that, read [`src/Odysseus.cs`](src/Odysseus.cs), [`src/SetupWizard.cs`](src/SetupWizard.cs) and [`installer/setup.nsi`](installer/setup.nsi), or build from them yourself:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

## What it changes and downloads

- Setup compiles the app on your PC into `%LOCALAPPDATA%\OdysseusTray`, using the C# compiler included with Windows. Setup does not ask for administrator rights.
- It adds an entry under Installed apps, plus the shortcuts and startup entry you choose. All are for your user account only.
- The tray app connects to Odysseus on your own PC and, for the model download, to `huggingface.co`. It has no analytics or update checks. If your Odysseus `.env` holds an `HF_TOKEN`, it is sent to Hugging Face with the download.
- Installing Odysseus or llama.cpp downloads them through `winget`, GitHub and the Python package index. Those programs have their own installers and terms. Odysseus downloads more components on its first start.

## Download the model

On first run a window offers to download Ajax. Pick **Standard** if unsure and press **Download**. To download nothing for now, pick **Skip** and press **Continue**; the tray menu has **Download the Ajax model...** for when you want it. If llama.cpp is missing, the app asks to install it. The app does not include the tool router; start it from Cookbook.

The tray looks for your Odysseus in the usual folders and in Docker. If it finds none, you can pick the folder or install Odysseus.

## Add a Hugging Face token

The installer window has an optional box for one. Leave it empty to skip, or make one:

1. Open [huggingface.co/settings/tokens](https://huggingface.co/settings/tokens) and sign in.
2. Press **Create new token**, choose **Read** (or **Read-Only**) and name it.
3. Copy it and paste it into the box.

Setup saves the token in the `.env` file of your Odysseus folder. Do not share it. You can delete it on the same Hugging Face page.

## Uninstall

Right-click the tray icon, choose **Change settings...**, then press **Uninstall...**. Windows **Installed apps** and the setup file lead to the same button. You get two choices:

- **Remove everything** (selected when it opens): deletes Odysseus, the tray icon, the widget, your chats and account, the Ajax model and, for Docker installs, its containers, images and volumes. You tick a box to confirm, because this cannot be undone. Git, Python, Docker and llama.cpp stay.
- **Keep Odysseus**: removes only the tray icon and widget.

## Run it with Docker

- A model downloaded by the tray runs on Windows itself, and Odysseus in Docker reaches it at `host.docker.internal`.

- The app runs `docker compose up -d` and starts Docker Desktop if needed.
- **Stop server** runs `docker compose stop`. **Exit** leaves the containers running.
- Model controls run `docker exec` in the Odysseus container. The saved launch settings, including environment variables such as `HF_TOKEN`, are written to `data/tray-model` in your Odysseus folder. Do not share that folder.

## Know what it does not do

- **Stop model** ends every `llama-server` and `llama_cpp.server` process on the PC and in the Odysseus container, including ones started by other programs.
- Cookbook can show a model as stopped after you restart it from the tray.
- On a native install, **Exit** also closes the server and models that the tray started.
- Native Odysseus on Windows runs agent commands without a sandbox ([setup guide](https://github.com/odysseus-dev/odysseus/blob/main/website/setup.md)). Review that setting before using the agent.

## What has been tested

This is an early version. We have run setup and uninstall on one Windows 11 PC. We have not yet confirmed model download or Docker control on Windows.

## Donate

The installer shows the same links while it installs.

Optional. [Ko-fi](https://ko-fi.com/pellizzaro), or Bitcoin (BTC) only: `bc1q90zk6dyeup3ngc4x3lllw0dlys95q7z3c88ad4`

<details>
<summary>Show QR code</summary>
<img src="assets/donate-btc.png" alt="QR code of the Bitcoin address" width="160">
</details>

## License

The app includes the [Outfit](https://github.com/Outfitio/Outfit-Fonts) font under the [SIL Open Font License](assets/fonts/OFL.txt).

MIT. Odysseus has its own license (AGPL-3.0-or-later) and is downloaded from its repository, not bundled here.
