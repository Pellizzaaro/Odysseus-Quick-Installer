![Odysseus Quick Installer](assets/banner.png)

> **Not associated with PewDiePie.** This is an independent, unofficial project. PewDiePie did not make, review, sponsor or endorse it, and neither did the maintainers of [Odysseus](https://github.com/odysseus-dev/odysseus). Report problems with this app here, not to them.

An installer that makes Odysseus, the self-hosted AI workspace, easier to set up on Windows, with or without Docker. It does everything for you. Well, most of it. It also adds Odysseus Companion, an app with a tray icon, a desktop widget and a quicker way to download Ajax, and works with an existing native or Docker installation.

## Know this before you install

Without Docker, Odysseus runs as your Windows user. Its AI agent can run commands that read, change or delete any file you can, including Odysseus's own saved logins.

To stop the agent from running commands, open **Settings > Agent Tools > Agent** in Odysseus and turn off **Run commands without a sandbox**. Odysseus turns it on by default. Chat works either way.

To keep those commands in a sandbox instead, choose **In Docker, using WSL 2** during setup. It takes more disk space: Docker and Odysseus used about 31 GB on our test PC.

## What it does

| Part | What it does |
|---|---|
| Installer | Sets up Odysseus directly on Windows, or in Docker with WSL 2 |
| Tray icon | Starts and stops the server and the model from the tray icon |
| Widget | Shows GPU, memory, CPU, temperature and reply speed |
| Model window | Downloads Ajax 9B (GGUF) in fewer steps than Cookbook, the download tool in Odysseus, and adds it to Odysseus |
| Log window | Shows what the server and model report |
| Uninstaller | Removes everything in one run, or only the tray and widget |

<img src="assets/installer.png" alt="Installer window listing what gets installed" width="600">

<p>
<img src="assets/menu.png" alt="Tray menu" height="360">
<img src="assets/widget.png" alt="Desktop widget" height="360">
<img src="assets/widget-small.png" alt="Collapsed widget" height="90">
</p>

We render these images from the app's code and fill them with sample values.

## What you need

- 64-bit Windows 10 or 11
- A graphics card with about 8 GB of memory or more to run Ajax on it, or enough RAM to run it on the processor, which is slower
- An NVIDIA card, if you want the widget to show temperature and power. Other cards show use and VRAM
- An internet connection to install Odysseus. Setup installs `winget` if Windows lacks it

## Install

1. Download `Odysseus-Quick-Installer-<version>.exe` from this repository's Releases page. Do not use copies from other sites.
2. Double-click it. Windows shows a warning because the file is not code-signed. Click **More info**, then **Run anyway**. Smart App Control can block the file with no such button.
3. Click **Next**, tick what you want, click **Install**, then **Finish**.

Setup checks for Odysseus before it adds anything. If you do not have it, choose **Install Odysseus**. A window then asks how to install it:

- **Directly on Windows** installs Git, Python 3.12, Odysseus and its packages.
- **In Docker, using WSL 2** installs Git, WSL 2, Docker Desktop and the Odysseus containers. If WSL 2 is missing, Windows asks for permission and needs a restart; open setup again afterwards and it continues. Docker Desktop is free for personal use, but larger companies must pay.

Both install `winget` first if Windows lacks it, and keep what you already have. You type no commands. The tray, widget and shortcuts are added after that. If you cancel, they are not.

## What it changes and downloads

- Setup compiles the app on your PC into `%LOCALAPPDATA%\OdysseusTray`, using the C# compiler included with Windows. Setup does not ask for administrator rights.
- It adds an entry under Installed apps, plus the shortcuts and startup entry you choose. All are for your user account only.
- The tray app connects to Odysseus on your own PC and, for the model download, to `huggingface.co`. It has no analytics or update checks. If your Odysseus `.env` holds an `HF_TOKEN`, it is sent to Hugging Face with the download.
- Installing Odysseus or llama.cpp downloads them through `winget`, GitHub and the Python package index. Those programs have their own installers and terms. Odysseus downloads more components on its first start.

## Download the model

Odysseus can already download Ajax through Cookbook. This is a quicker way: on first run, a window offers to download it. Pick **Standard** if unsure and press **Download**. To download nothing for now, pick **Skip** and press **Continue**; the tray menu has **Download the Ajax model...** for when you want it. **Choose what runs it** lets you pick the graphics card or the processor and RAM. If llama.cpp is missing, the app asks to install it. The app does not include the tool router; start it from Cookbook.

The tray looks for your Odysseus in the usual folders and in Docker. If it finds none, you can pick the folder or install Odysseus.

## Uninstall

Right-click the tray icon, choose **Change settings...**, then press **Uninstall...**. Windows **Installed apps** and the setup file lead to the same button. You get two choices:

- **Remove everything** (selected when it opens): deletes Odysseus, the tray icon, the widget, your chats and account, the Ajax model and, for Docker installs, its containers, images and volumes. You tick a box to confirm, because this cannot be undone. You can also tick Git, Python 3.12, llama.cpp, FFmpeg, winget, the download caches and Docker Desktop. They stay unless you tick them, because other programs may use them.
- **Keep Odysseus**: removes only the tray icon and widget.

At the end, the uninstaller checks every item again and lists what it removed and what stayed. WSL 2 always stays.

## Run it with Docker

- A model downloaded by the tray runs on Windows itself, and Odysseus in Docker reaches it at `host.docker.internal`.

- The app runs `docker compose up -d` and starts Docker Desktop if needed.
- **Stop server** runs `docker compose stop`. **Exit** leaves the containers running.
- Model controls run `docker exec` in the Odysseus container. The saved launch settings, including environment variables such as `HF_TOKEN`, are written to `data/tray-model` in your Odysseus folder. Do not share that folder.

## Know what it does not do

- **Stop model** ends every `llama-server` and `llama_cpp.server` process on the PC and in the Odysseus container, including ones started by other programs.
- Cookbook can show a model as stopped after you restart it from the tray.
- On a native install, **Exit** also closes the server and models that the tray started.

## What has been tested

This is an early version, tested on one Windows 11 PC with an RTX 4070. Both ways to install work there, and Ajax answers in the chat. We have not yet confirmed AMD or Intel cards, running Ajax on the processor, or installing WSL 2 on a PC that never had it.

## Donate

The installer shows the same links while it installs.

Optional. [Ko-fi](https://ko-fi.com/pellizzaro), or Bitcoin (BTC) only: `bc1q90zk6dyeup3ngc4x3lllw0dlys95q7z3c88ad4`

<details>
<summary>Show QR code</summary>
<img src="assets/donate-btc.png" alt="QR code of the Bitcoin address" width="160">
</details>

## License

The app includes the [Outfit](https://github.com/Outfitio/Outfit-Fonts) font under the [SIL Open Font License](assets/fonts/OFL.txt).

Free to use for any purpose, paid work included, under the [Odysseus Quick Installer Free Redistribution License](LICENSE). You may change and share it, but only free of charge and with the license and credit to Luiz Pellizzaro included. Odysseus has its own license (AGPL-3.0-or-later) and is downloaded from its repository, not bundled here.
