# Mimari (ARCHITECTURE)

Upstream Soft Color Calibrator 0.1.1 (`03b62e0`) üzerine kurulu. Bu belge mevcut yapıyı ve bu fork'un ekleyeceği
parçaları gösterir. Satır sayıları yaklaşıktır (2026-12-17).

## Projeler

| Proje | Hedef | Ne yapar |
|---|---|---|
| `SoftCal.Core` (~7,7k) | net10.0 | Platformdan bağımsız: ölçüm planı (`QuickPlan`), null eşleme (`NullMatching`), ölçüm teçhizatı (`MeasurementRig`), ton eğrisi/gamma (`MonotoneCubic`, `GammaAnalysis`, `StandardCurves`), ekran analizi, OSD danışmanı (`OsdAdvisor`), beyaz eşleme (`WhiteMatch`), EDID ve `DisplayKey`, renk matematiği |
| `SoftCal.Windows` (~5,3k) | net10.0-windows | DisplayConfig ile ekran listesi, DDC/CI (`DdcCiChannel`, `DdcValueGuard`), gamma rampası ve tutucusu, Windows renk profilleri (WCS), HDR/ACM, Gece Işığı okuma, D3D tam ekran desen penceresi, güvenlik günlüğü + guardian, yükseltilmiş yardımcı |
| `SoftCal.App` (~9,2k) | WPF | Dört adımlı akış (monitör → kamera → ölçüm → sonuç), profiller, ICC kurulum/yükleyici, simülatör |
| `SoftCal.Icc` (~0,5k) | net10.0 | ICC v2.4 + `vcgt` yazma/okuma |
| `SoftCal.Instruments.Webcam` (~3,1k) | Windows | Media Foundation webcam, kontrol kilidi + geri yükleme |
| `SoftCal.Instruments.Phone` (~0,6k) | Windows | Telefonu bulma ve ölçüm aracı olarak kullanma |
| `SoftCal.Instruments.Simulated` (~0,9k) | net10.0 | Sanal ekran, kamera, OSD (donanımsız test) |
| `SoftCal.Remote` (~1,9k) | net10.0 | Telefon↔PC protokolü (WebSocket, eşleşme, saat senkronu, YUV/RAW istatistikleri) |
| `SoftCal.Phone` (~2,3k) | net-android | Android SoftCal Camera (Camera2 MANUAL_SENSOR/RAW) — çözümde değil, ayrı derlenir |
| `SoftCal.Phone.iOS` (~2,0k) | net10.0-ios | iOS SoftCal Camera (AVFoundation) — yalnızca Mac'te derlenir |
| `tools/SoftCal.FeasibilityHarness` | Windows | Komut satırı tanı/deney aracı (`list`, `state`, `probe` salt okunur) |

## Ölçüm hattı (mevcut)
```
Desen (D3DPatchWindow, piksel-kesin) → Kamera (webcam / telefon / simülatör)
  → IMeasurementInstrument: kilit raporu + kare başına ROI istatistiği
  → MeasurementRig: yerleşme, pozlama, ortalama, hareket kontrolü
  → NullMatching: referans çizgi deseni ile düz griyi palindromik A-B-C-C-B-A dizilerle karşılaştır
  → ToneCurve (monoton kübik) → GammaAnalysis / DisplayAnalysis / OsdAdvisor / WhiteMatch
  → Uygula: DDC (DdcValueGuard) veya ICC+vcgt (CalibrationInstaller) — her değişiklik StateJournal'a önce yazılır
```

## Güvenlik ve geri alma (mevcut)
- `StateJournal` (`%LOCALAPPDATA%\SoftColorCalibrator\journal`): her geri alınabilir değişiklik uygulanmadan önce
  atomik olarak (geçici dosya + taşıma) kaydedilir, geri alınınca silinir.
- `Guardian`: uygulamanın ikinci kopyası, ebeveyn ölünce günlükteki her şeyi geri yükler (sert çökmede bile).
- `StateRecovery`: türe göre geri yükleyici (gamma rampası, kamera, HDR/ACM, DDC). Cihaz yoksa `Deferred`, kayıt kalır.
- DDC: orijinal ilk yazmadan önce günlüğe; her yazma okunarak doğrulanır; capabilities isteği gönderilmez; zaman aşımı
  olan kanal "stalled" olur; yazma bütçesi monitör belleğini korur.
- Kimlik: `DisplayKey` EDID alanlarının SHA-256 özeti (seri numarası açığa çıkmaz); aynı EDID'li iki monitör için
  bağlantı noktası ayırt edici olarak eklenir. DDC kanal anahtarı aygıt yolu + fiziksel monitör sırası.

## Bu fork'un ekleyecekleri (plan)
```
SoftCal.Core
  └─ PhotoCapture/            (yeni) Fotoğraf planı, desen kimlikleri, kare-içi karşılaştırma analizi, kalite durumu
SoftCal.Imaging               (yeni, Windows) Dosya içe aktarma: WIC (JPEG/PNG/TIFF/HEIC*), DNG okuyucu, EXIF/DNG metadata,
                              doğrusallık/siyah-beyaz seviyesi kontrolü
SoftCal.App
  ├─ Localization/            (yeni) .resx tabanlı tr-TR varsayılan, en yedek
  └─ Photo mode UI            (yeni) Desen gösterme, çekim yönergesi, sürükle-bırak içe aktarma, sonuç
```
Ölçüm sonuçları açık kalite durumu taşır: `measured_relative`, `estimated`, `unavailable`, `simulated` + gerekçe listesi.

## Veri ve gizlilik
Tüm veriler yerelde (`%LOCALAPPDATA%\SoftColorCalibrator`). Ağ yalnızca telefon bağlantısı sırasında, yerel ağda.
Telemetri yok. Fotoğraf modu ağ gerektirmez (dosya seçimi/sürükle-bırak).
