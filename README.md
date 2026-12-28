# Rigol DHO1104 Power Analyzer

**English** | [Türkçe](#turkce)

Project Version : V0.1  
Web Site : [www.firatdeveci.com](https://www.firatdeveci.com/)  
Author : FIRAT DEVECI

This is a PC program that turns a Rigol DHO1104 oscilloscope into a power analyzer. It controls the scope over the network, reads the raw samples and calculates power quality, harmonics, spectrum, efficiency and 3-phase power.

It is a single exe: no installation, no extra files. Turkish and English, dark and light theme.

![Power Quality](docs/power.png)

## Features

- **Live Screen**: the scope's screen on the PC with mouse control, screenshots (PNG) and video recording (MP4)
- **Power Quality**: V, I, P, S, Q, PF, cos φ, THD, crest factor, frequency and vector diagram
- **Harmonics**: table and bar graph with the limits of IEC 61000-3-2 and EN 61000-3-2 AM 14
- **FFT**: spectrum with peak search, and a conducted EMI pre-test with quasi-peak and average detectors against EN 55032 and EN 55015 limits
- **Efficiency**: input and output power at the same time, up to 4 outputs measured one after the other
- **3-Phase Power**: 3-wire measurement with two wattmeters, unbalance and vector diagram
- **Auto Setup**: finds suitable scope settings and takes one single shot; the scope is not triggered continuously
- **Files**: save a measurement and open it again later, PDF report, Excel and CSV export
- **Wiring Help**: connection diagrams for every measurement
- **Demo Scope**: try the program without a scope

| Harmonics | FFT |
| --- | --- |
| ![Harmonics](docs/harmonics.png) | ![FFT](docs/fft.png) |
| **Efficiency** | **3-Phase Power** |
| ![Efficiency](docs/efficiency.png) | ![3-Phase Power](docs/three-phase.png) |
| **Live Screen (Turkish)** | **Wiring Help** |
| ![Live Screen](docs/live.png) | ![Wiring Help](docs/help.png) |

The pictures marked DEMO show the built-in demo scope. The live screen is from a real scope.

## How to Use

1. Download [RigolPowerAnalyzer.exe](bin/RigolPowerAnalyzer.exe) and start it. You need Windows with .NET Framework 4.8.
2. Connect the scope to the same network as the PC.
3. Type the IP address of the scope, or press **Find Scope**, then press **Connect**.
4. Set the probe ratio of each channel on the scope, and choose A as the unit of a current channel.
5. Open a measurement tab and press **Auto Setup** or **Single Shot**.

To try it without a scope, choose **Demo Scope** as the address.

## Supported Scopes

The program is written for and tested with the DHO1104, which may report itself as HDO1104. It also contains settings for the HDO1204 and the DHO800/DHO900 series. Other models may work, but they were not tried.

## Accuracy Test

The program was checked with known signals from a signal generator (MHS-5200A): sine, square, triangle, pulse and distorted waves from 5 Hz to 100 kHz.

| Value | Largest Difference | Compared With |
| --- | --- | --- |
| Active power P | 0.99 % of S on a very small signal (0.14 VA), otherwise 0.54 % of S | The scope's own measurement |
| THD | 0.14 points (0.48 points on a 10 % pulse, whose real duty is about 9.96 %) | The wave that was set |
| cos φ | 0.005 | The wave that was set |

No calibrated reference instrument was used.

## Build

Run `build.ps1` in PowerShell. It uses the compiler that comes with .NET Framework, and Visual Studio is not needed. The result is `bin\RigolPowerAnalyzer.exe`.

`tests\run.ps1` builds and runs the tests without a scope.

## Please Note

- The limit checks are pre-tests. They do not replace a measurement in an accredited laboratory.
- All channels of the scope share one ground, which is tied to earth. Use only differential or isolated probes on the mains.
- I am not responsible for any problems that may occur to your device.
- This is an independent project. It is not connected with Rigol.

## License

GNU General Public License v3.0, see [LICENSE](LICENSE).

V0.1 - First Release

info [@] firatdeveci.com

---

<a id="turkce"></a>

# Türkçe

Bu program, Rigol DHO1104 osiloskobu bir güç analizörüne dönüştürür. Skopu ağ üzerinden kontrol eder, ham örnekleri okur; güç kalitesi, harmonik, spektrum, verim ve 3 faz güç değerlerini hesaplar.

Tek bir exe dosyasıdır: kurulum gerekmez, yanında başka dosya istemez. Türkçe ve İngilizce, koyu ve açık tema vardır.

## Özellikler

- **Canlı Ekran**: skop ekranı bilgisayarda; fareyle kontrol, ekran görüntüsü (PNG) ve video kaydı (MP4)
- **Güç Kalitesi**: V, I, P, S, Q, PF, cos φ, THD, tepe faktörü, frekans ve vektör diyagramı
- **Harmonikler**: IEC 61000-3-2 ve EN 61000-3-2 AM 14 sınırlarıyla tablo ve çubuk grafik
- **FFT**: tepe aramalı spektrum; EN 55032 ve EN 55015 sınırlarına göre quasi-peak ve average dedektörlü iletkenlik EMI ön testi
- **Verim**: giriş ve çıkış gücü aynı anda ölçülür; en çok 4 çıkış sırayla ölçülür
- **3-Faz Güç**: iki wattmetre yöntemiyle 3 telli ölçüm, dengesizlik ve vektör diyagramı
- **Otomatik Ayar**: uygun skop ayarlarını bulur ve tek ölçüm alır; skop sürekli tetiklenmez
- **Dosyalar**: ölçümü kaydedip sonra yeniden açma, PDF rapor, Excel ve CSV
- **Bağlantı Yardımı**: her ölçüm için bağlantı şeması
- **Demo Skop**: programı skop olmadan deneme

Ekran resimleri yukarıdaki İngilizce bölümdedir. DEMO yazan resimler programın kendi demo skopuyla, canlı ekran resmi gerçek bir skopla alınmıştır.

## Kullanım

1. [RigolPowerAnalyzer.exe](bin/RigolPowerAnalyzer.exe) dosyasını indirip çalıştırın. .NET Framework 4.8 yüklü bir Windows gerekir.
2. Skopu bilgisayarla aynı ağa bağlayın.
3. Skopun IP adresini yazın veya **Skop Ara** düğmesine basın, sonra **Bağlan** deyin.
4. Skopta her kanalın prob oranını ayarlayın, akım kanalının birimini A seçin.
5. Bir ölçüm sekmesi açıp **Otomatik Ayar** veya **Tek Ölçüm** düğmesine basın.

Skop olmadan denemek için adres olarak **Demo Skop** seçin.

## Desteklenen Skoplar

Program DHO1104 için yazıldı ve onunla denendi. Bu skop kendini HDO1104 olarak da tanıtabilir. HDO1204 ve DHO800/DHO900 serisi için de ayarlar içerir. Diğer modeller çalışabilir, ancak denenmedi.

## Doğruluk Testi

Program, sinyal jeneratöründen (MHS-5200A) verilen bilinen sinyallerle denendi: 5 Hz ile 100 kHz arasında sinüs, kare, üçgen, darbe ve bozuk dalgalar.

| Değer | En Büyük Fark | Neye Göre |
| --- | --- | --- |
| Aktif güç P | Çok küçük bir sinyalde (0,14 VA) S'nin % 0,99'u, diğerlerinde % 0,54'ü | Skopun kendi ölçümü |
| THD | 0,14 puan (% 10 darbede 0,48 puan; gerçek darbe genişliği yaklaşık % 9,96) | Verilen dalga |
| cos φ | 0,005 | Verilen dalga |

Kalibre edilmiş bir referans cihaz kullanılmadı.

## Derleme

PowerShell'de `build.ps1` dosyasını çalıştırın. .NET Framework ile gelen derleyiciyi kullanır, Visual Studio gerekmez. Sonuç `bin\RigolPowerAnalyzer.exe` dosyasıdır.

`tests\run.ps1` testleri skop olmadan derler ve çalıştırır.

## Lütfen Dikkat

- Sınır kontrolleri ön testtir, akredite bir laboratuvardaki ölçümün yerini tutmaz.
- Skopun bütün kanallarının toprağı ortaktır ve şebeke toprağına bağlıdır. Şebekede yalnız diferansiyel veya izole prob kullanın.
- Cihazınızda oluşabilecek sorunlardan sorumlu değilim.
- Bu bağımsız bir projedir, Rigol ile bağlantısı yoktur.

## Lisans

GNU General Public License v3.0, bkz. [LICENSE](LICENSE).
