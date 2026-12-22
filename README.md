<p align="right"><a href="README.tr.md">Türkçe</a></p>

![Monimatch: two screens, close colors. Before: one screen looks yellow, the other blue. After: both look nearly the same.](docs/assets/cover-en.png)

# Monimatch

Put a white window across two monitors and it often turns into two colors: a bit yellow on one side, a bit blue on the
other. Monimatch looks at both screens through your iPhone's camera and brings their whites and grays together. It is
free and made for Windows 11.

**[Download for Windows](https://github.com/Kaanahmet070/monimatch/releases/latest)** (the file is not signed yet, so Windows may warn about an unknown publisher)

## How it works

![Scan the code, show both screens to the phone, done.](docs/assets/steps-en.png)

Monimatch shows the same test cards on both screens and compares how the camera sees their grays. It then corrects the
screens, looks again, and repeats until they are close. The best result is installed in Windows as a color profile for
each screen, so it applies in every program and stays after a restart. **Undo the correction** takes it back, and so does
uninstalling.

When live scanning starts, the iPhone says that the connection is not private. That is expected: the page comes from your
own PC and not from the internet. Go on only if you scanned the code on your own screen.

## The app

| Start | Result |
|---|---|
| ![The start screen, with three things to prepare and the button Match the colors](docs/assets/app-start-en.png) | ![The result screen: the colors are now very close](docs/assets/app-done-en.png) |

It speaks English, German, Spanish and Turkish. Behind **Advanced tools** are the tools of the project it is based on, for
setting one monitor at a time:

<img src="docs/assets/app-tools-en.png" alt="The advanced tools: display, panel type and profile" width="620">

## What came out on our desk

![First run: 104%, then 25%, then 4%. Second run: 86%, then 43%, then 3.5%.](docs/assets/result-en.png)

## Your photos

![The iPhone sends the pictures over your own Wi-Fi to your PC. Nothing goes to the internet.](docs/assets/privacy-en.png)

## What you need

- Windows 11 (64-bit) and two monitors, with HDR off
- An iPhone on the same network as the PC
- A dark room for a few minutes

## What it does not do

- It compares, it does not measure absolute color. For print or film work you need a colorimeter.
- It does not match brightness, and vivid colors can still differ.
- This is an early version, tried on one desk so far. If something goes wrong, please
  [open an issue](https://github.com/Kaanahmet070/monimatch/issues).

## Build

You need the .NET SDK named in `global.json`, and Inno Setup 6 for the installer.

```
dotnet build SoftColorCalibrator.slnx -c Release
dotnet test --solution SoftColorCalibrator.slnx -c Release --no-build
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

## Where it comes from

Monimatch is a modified version, changed since December 2026, of
[Soft Color Calibrator](https://github.com/alexandrewillame/soft-color-calibrator) by Alexandre Willame, and has no official
tie to its author. The original sets a monitor's own brightness, contrast and color values with a webcam or its phone app;
that part is still in here, and its [README](https://github.com/alexandrewillame/soft-color-calibrator#readme) explains it.
Please report problems with Monimatch here, not there.

[GPL-3.0](LICENSE). Other people's work inside: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
