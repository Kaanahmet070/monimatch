<p align="right"><a href="README.md">English</a></p>

![Monimatch: iki ekran, yakın renkler. Önce biri sarı, diğeri mavi; sonra ikisi neredeyse aynı.](docs/assets/cover-tr.png)

# Monimatch

Beyaz bir pencereyi iki monitörün ortasına koyduğunda çoğu zaman iki ayrı renk görürsün: bir yarısı sarımsı, diğeri
mavimsi. Monimatch iki ekrana iPhone kamerasıyla bakar, beyazlarını ve grilerini birbirine yaklaştırır. Ücretsizdir ve
Windows 11 içindir.

**[Windows için indir](https://github.com/Kaanahmet070/monimatch/releases/latest)** (dosya henüz imzalı değil, Windows "bilinmeyen yayıncı" diye uyarabilir)

## Nasıl çalışır?

![Kodu okut, iki ekranı telefona göster, bitti.](docs/assets/steps-tr.png)

Monimatch iki ekranda aynı test kartlarını açar ve kameranın gördüğü grileri karşılaştırır. Sonra ekranları düzeltir,
yeniden bakar ve yaklaşana kadar bunu tekrarlar. En iyi sonuç, her ekran için bir renk profili olarak Windows'a yüklenir;
bütün programlarda geçerlidir ve bilgisayar yeniden başlayınca da kalır. **Düzeltmeyi geri al** düğmesi eski hâle döndürür,
uygulamayı kaldırmak da öyle.

Canlı tarama başlarken iPhone, bağlantının gizli olmadığını söyler. Bu beklenen bir uyarıdır: sayfa internetten değil,
kendi bilgisayarından gelir. Yalnızca kendi ekranındaki kodu okuttuysan devam et.

## Uygulama

| Başlangıç | Sonuç |
|---|---|
| ![Üç hazırlık maddesi ve Renkleri eşitle düğmesiyle başlangıç ekranı](docs/assets/app-start-tr.png) | ![Sonuç ekranı: renkler artık çok yakın](docs/assets/app-done-tr.png) |

Türkçe, İngilizce, Almanca ve İspanyolca çalışır. **Gelişmiş araçlar**ın arkasında, temel aldığımız projenin tek monitörü
ayarlayan araçları durur:

<img src="docs/assets/app-tools-tr.png" alt="Gelişmiş araçlar: ekran, panel türü ve profil" width="620">

## Bizim masamızda ne çıktı?

![İlk deneme: %104, sonra %25, sonra %4. İkinci deneme: %86, sonra %43, sonra %3,5.](docs/assets/result-tr.png)

## Fotoğrafların

![iPhone fotoğrafları kendi Wi-Fi ağından bilgisayarına gönderir. İnternete hiçbir şey gitmez.](docs/assets/privacy-tr.png)

## Ne gerekir?

- Windows 11 (64 bit) ve iki monitör; HDR kapalı olmalı
- Bilgisayarla aynı ağda bir iPhone
- Birkaç dakikalığına karanlık bir oda

## Ne yapmaz?

- Karşılaştırır, mutlak rengi ölçmez. Baskı veya film işi için ölçüm cihazı gerekir.
- Parlaklığı eşitlemez, canlı renklerde fark kalabilir.
- Bu erken bir sürüm ve şimdiye kadar tek bir masada denendi. Bir sorun çıkarsa
  [buraya yaz](https://github.com/Kaanahmet070/monimatch/issues).

## Nereden geliyor?

Monimatch, Alexandre Willame'ın [Soft Color Calibrator](https://github.com/alexandrewillame/soft-color-calibrator)
projesinin Aralık 2026'dan beri değiştirilmiş sürümüdür; yazarla resmî bir bağı yoktur. Kaynak kodundan derleme adımları
[İngilizce sayfada](README.md#build). Lisans: [GPL-3.0](LICENSE). İçindeki başkalarına ait işler:
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
