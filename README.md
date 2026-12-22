<p align="center"><img src="docs/assets/monimatch.svg" alt="" width="112"></p>

# Monimatch

**Two monitors side by side, one bluish, one yellowish? Monimatch looks at both through your iPhone's camera and brings
their whites and grays together.** Free, for Windows 11. [Türkçe](#türkçe)

- Nothing to install on the phone: scan a code, a page opens in Safari.
- The photos go from the phone to your PC over your own network, and nowhere else.
- The app speaks English, German, Spanish and Turkish.
- One button takes the correction back. So does uninstalling.

**[Download for Windows](https://github.com/Kaanahmet070/monimatch/releases/latest)** (free; the file is not signed yet, so Windows may warn)

## How it works

1. Press **Match the colors** and scan the code with the iPhone.
2. Point the camera at both screens, with the lights off.
3. Monimatch measures the difference, corrects it and measures again. The best result is installed in Windows.

On the desk it was developed on (a laptop panel and a Samsung monitor), the largest color difference between the grays of
the two screens, as the phone's camera saw it, went from 104 % to 4 % in one run and from 86 % to 3.5 % in another. That
is one desk, not a laboratory; your screens will give other numbers.

## What it does not do

- It compares, it does not measure absolute color. For print or film work you need a colorimeter.
- It does not match brightness, and vivid colors can still differ.
- It does not work while HDR is on. Matching has only been tried with an iPhone.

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

## Türkçe

**Yan yana iki monitörden biri mavimsi, diğeri sarımsı mı? Monimatch ikisine iPhone kamerasıyla bakar, beyazlarını ve
grilerini birbirine yaklaştırır.** Windows 11 için, ücretsiz.

**[Windows için indir](https://github.com/Kaanahmet070/monimatch/releases/latest)** (dosya henüz imzalı değil, Windows uyarabilir)

1. **Renkleri eşitle**'ye bas, çıkan kodu iPhone ile okut. Telefona bir şey kurulmaz.
2. Işıkları kapat, iki ekranı birden kareye al.
3. Monimatch ölçer, düzeltir, yeniden ölçer. En iyi sonuç Windows'a yüklenir; tek düğmeyle geri alınır.

Fotoğraflar yalnızca kendi ağından bilgisayarına gider. Parlaklığı eşitlemez, canlı renklerde fark kalabilir, HDR açıkken
çalışmaz ve ölçüm cihazının yerini tutmaz.

Monimatch, Alexandre Willame'ın Soft Color Calibrator projesinin değiştirilmiş sürümüdür; yazarla resmî bir bağı yoktur.
