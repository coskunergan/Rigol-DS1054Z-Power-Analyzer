# Rigol DS1054Z Power Analyzer

**English** | [Türkçe](#turkce)

Project Version : V0.1.3 (Rust, Linux)  
Original Program and Design : FIRAT DEVECI, [www.firatdeveci.com](https://www.firatdeveci.com/)

This is a Linux program that turns a Rigol DS1054Z oscilloscope into a power analyzer. It controls the scope over the network, reads the raw samples and calculates power quality, harmonics, spectrum, efficiency and 3-phase power.

It is a Rust port of Fırat Deveci's C# program [Rigol DHO1104 Power Analyzer](https://github.com/firatdeveci/Rigol-DHO1104-Power-Analyzer), adapted to the DS1054Z. The layout, colours and order of the tabs follow the original. Turkish and English, dark and light theme.

![Power Quality](docs/ds1054z/power.png)

## Features

- **Live Screen**: the scope's screen on the PC with mouse control, screenshots (PNG) and video recording (MP4)
- **Power Quality**: V, I, P, S, Q, PF, cos φ, THD, crest factor, frequency and vector diagram
- **Harmonics**: table and bar graph with the limits of IEC 61000-3-2 and EN 61000-3-2 AM 14
- **FFT**: spectrum with peak search, and a conducted EMI pre-test with quasi-peak and average detectors against EN 55032 and EN 55015 limits
- **Efficiency**: input and output power at the same time, up to 4 outputs measured one after the other
- **3-Phase Power**: 3-wire measurement with two wattmeters, unbalance and vector diagram
- **Auto Setup**: finds suitable scope settings and takes one single shot
- **Files**: save a measurement and open it again later, PDF report, Excel and CSV export
- **Wiring Help**: connection diagrams for every measurement
- **Demo Scope**: try the program without a scope

| Harmonics | FFT |
| --- | --- |
| ![Harmonics](docs/ds1054z/harmonics.png) | ![FFT](docs/ds1054z/fft.png) |
| **EMI Pre-Test** | **Efficiency** |
| ![EMI Pre-Test](docs/ds1054z/emi.png) | ![Efficiency](docs/ds1054z/efficiency.png) |
| **3-Phase Power** | **Wiring Help** |
| ![3-Phase Power](docs/ds1054z/three-phase.png) | ![Wiring Help](docs/ds1054z/help.png) |

The pictures marked DEMO show the built-in demo scope. The live screen below is from a real DS1054Z.

![Live Screen](docs/ds1054z/live.png)

## Build and Run

You need [Rust](https://rustup.rs) and a C linker (`build-essential` on Ubuntu). It was built with Rust 1.98.1 on Ubuntu 26.04.

```bash
git clone https://github.com/coskunergan/Rigol-DS1054Z-Power-Analyzer.git
cd Rigol-DS1054Z-Power-Analyzer/rust
cargo build --release
./target/release/rigol-power-analyzer
```

The result is one file without further files beside it. Video recording also needs `ffmpeg`.

## Connect the Scope to the Network

The program uses the LAN socket of the scope (TCP port 5555). USB is not supported.

1. Plug a network cable into the scope and your router.
2. Press the **Utility** key on the scope.
3. In the menu on the right of the screen press **IO Setting**, then **LAN Conf.**
4. Press **Configure** and set **DHCP** to **Yes**, then press **Apply**.
5. When **Net Config Success!** appears, read the **IP Address**. This is the address for the program.

![Lan Setting](docs/ds1054z/lan.png)

An address that starts with 169.254 means that the scope got none from the router: check the cable and that DHCP is on Yes. The router may give another address later; **Find Scope** finds it again.

## How to Use

1. Type the IP address of the scope, or press **Find Scope**, then press **Connect**.
2. Set the probe ratio of each channel on the scope, and choose A as the unit of a current channel.
3. Open a measurement tab and press **Auto Setup** or **Single Shot**.

To try it without a scope, choose **Demo Scope** as the address.

## What Is Different on the DS1054Z

- It has no live video like the DHO1104. The live screen has three picture modes instead:
  - **RAW**: the program reads the points of the curves and draws them itself, about 16 pictures a second. Channels take turns, so with four channels on each curve is renewed about 4 times a second. The menus and texts around the grid come from a screenshot that is renewed when settings change.
  - **BMP**: whole screenshots, about 2 a second.
  - **PNG**: whole screenshots, about 72 to 85 a minute.
- It has no touch screen. With **Mouse Control** on, the program presses the keys of the scope instead:
  - Click the menu buttons on the right, a line of an open list, the measurements on the left (their title switches between horizontal and vertical) or a channel name. As on the scope itself, the name of the channel whose menu is open switches it off.
  - The wheel turns the multifunction knob, pressing the wheel presses the knob. Over the left and right column the wheel changes the page.
  - The scope shows the result after about a second. The key commands are not in Rigol's manual; the names come from the notes of [SillyScoper](https://github.com/KrizzleTech/sillyscoper).
- It has 8-bit samples instead of 12-bit ones, so small signals and the EMI pre-test show more noise. Use as much of the screen height as possible.
- A single shot with 300,000 points takes 4 to 6 seconds; millions of points take half a minute or more.
- With the 100 MHz option the scope calls itself DS1104Z. The program shows DS1054Z.

## Supported Scopes

The program was tested with one DS1054Z (firmware 00.04.04.SP4, with the 100 MHz option). Other DS1000Z models should be alike, but they were not tried. The settings of the DHO800/DHO900/DHO1000 series were taken over from the original program and were not tried with this version either.

## What Was Tested

- On the real scope: connecting, finding it in the network, live screen, screenshot, video, a single shot in every measurement tab, and Auto Setup as far as the missing current signal allowed. The EMI pre-test was run only with the demo scope.
- The 1 kHz signal of the scope's own probe output: the program shows 1.000 kHz and 2.96 to 2.99 V peak to peak, the scope itself 1.00 kHz and 3.04 V.
- Calculations with computed waves whose values are known, for 8-bit samples too.
- Lost, silent, very slow and nonsensical connections: the window goes on and the program recovers.

**Mains voltage, real currents and loads have not been measured with this version yet**, and no calibrated reference instrument was used. The accuracy figures of the original program were taken with a DHO1104 and do not hold for the DS1054Z.

`cargo test` in the folder `rust` runs the tests without a scope.

## Please Note

- The limit checks are pre-tests. They do not replace a measurement in an accredited laboratory.
- All channels of the scope share one ground, which is tied to earth. Use only differential or isolated probes on the mains.
- Nobody but you is responsible for problems that may occur to your device.
- This is an independent project. It is not connected with Rigol.

## Original Program

Fırat Deveci's C# source for Windows and the DHO1104 is still in this repository without changes (`src`, `tests`, `build.ps1`). The Rust program is in the folder `rust`.

## License

GNU General Public License v3.0, see [LICENSE](LICENSE). The program contains the Liberation Sans fonts under their [own license](rust/assets/LiberationSans-LICENSE.txt).

---

<a id="turkce"></a>

# Türkçe

Bu Linux programı, Rigol DS1054Z osiloskobu bir güç analizörüne dönüştürür. Skopu ağ üzerinden kontrol eder, ham örnekleri okur; güç kalitesi, harmonik, spektrum, verim ve 3 faz güç değerlerini hesaplar.

Fırat Deveci'nin C# ile yazdığı [Rigol DHO1104 Power Analyzer](https://github.com/firatdeveci/Rigol-DHO1104-Power-Analyzer) programının DS1054Z'ye uyarlanmış Rust çevirisidir. Yerleşim, renkler ve sekme sırası özgün programa uyar. Türkçe ve İngilizce, koyu ve açık tema vardır.

## Özellikler

- **Canlı Ekran**: skop ekranı bilgisayarda; fareyle kontrol, ekran görüntüsü (PNG) ve video kaydı (MP4)
- **Güç Kalitesi**: V, I, P, S, Q, PF, cos φ, THD, tepe faktörü, frekans ve vektör diyagramı
- **Harmonikler**: IEC 61000-3-2 ve EN 61000-3-2 AM 14 sınırlarıyla tablo ve çubuk grafik
- **FFT**: tepe aramalı spektrum; EN 55032 ve EN 55015 sınırlarına göre quasi-peak ve average dedektörlü iletkenlik EMI ön testi
- **Verim**: giriş ve çıkış gücü aynı anda ölçülür; en çok 4 çıkış sırayla ölçülür
- **3-Faz Güç**: iki wattmetre yöntemiyle 3 telli ölçüm, dengesizlik ve vektör diyagramı
- **Otomatik Ayar**: uygun skop ayarlarını bulur ve tek ölçüm alır
- **Dosyalar**: ölçümü kaydedip sonra yeniden açma, PDF rapor, Excel ve CSV
- **Bağlantı Yardımı**: her ölçüm için bağlantı şeması
- **Demo Skop**: programı skop olmadan deneme

Ekran resimleri yukarıdaki İngilizce bölümdedir. DEMO yazan resimler programın kendi demo skopuyla, canlı ekran resmi gerçek bir DS1054Z ile alınmıştır.

## Derleme ve Çalıştırma

[Rust](https://rustup.rs) ve bir C bağlayıcısı (Ubuntu'da `build-essential`) gerekir. Ubuntu 26.04 üzerinde Rust 1.98.1 ile derlendi.

```bash
git clone https://github.com/coskunergan/Rigol-DS1054Z-Power-Analyzer.git
cd Rigol-DS1054Z-Power-Analyzer/rust
cargo build --release
./target/release/rigol-power-analyzer
```

Sonuç tek dosyadır, yanında başka dosya istemez. Video kaydı için ayrıca `ffmpeg` gerekir.

## Skopu Ağa Bağlama

Program skopun LAN bağlantısını (TCP 5555 portu) kullanır. USB desteklenmez.

1. Ağ kablosunu skopa ve modeme takın.
2. Skopta **Utility** tuşuna basın.
3. Ekranın sağındaki menüden **IO Setting**, sonra **LAN Conf.** seçin.
4. **Configure** ile **DHCP** seçeneğini **Yes** yapın, sonra **Apply** tuşuna basın.
5. **Net Config Success!** yazınca **IP Address** satırını okuyun. Programa bu adres yazılır ([ekran resmi](docs/ds1054z/lan.png)).

Adres 169.254 ile başlıyorsa skop modemden adres alamamıştır: kabloyu ve DHCP'nin Yes olduğunu kontrol edin. Modem ileride başka bir adres verebilir; **Skop Ara** onu yeniden bulur.

## Kullanım

1. Skopun IP adresini yazın veya **Skop Ara** düğmesine basın, sonra **Bağlan** deyin.
2. Skopta her kanalın prob oranını ayarlayın, akım kanalının birimini A seçin.
3. Bir ölçüm sekmesi açıp **Otomatik Ayar** veya **Tek Ölçüm** düğmesine basın.

Skop olmadan denemek için adres olarak **Demo Skop** seçin.

## DS1054Z'de Farklı Olanlar

- Skop, DHO1104 gibi canlı video vermez. Onun yerine canlı ekranın üç görüntü modu vardır:
  - **RAW**: program dalga noktalarını okuyup kendisi çizer, saniyede yaklaşık 16 kare. Kanallar sırayla okunur; dört kanal açıkken her dalga saniyede yaklaşık 4 kez yenilenir. Izgaranın çevresindeki menü ve yazılar, ayar değişince yenilenen ekran görüntüsünden gelir.
  - **BMP**: tam ekran görüntüsü, saniyede yaklaşık 2 kare.
  - **PNG**: tam ekran görüntüsü, dakikada yaklaşık 72-85 kare.
- Dokunmatik ekranı yoktur. **Fareyle Kontrol** açıkken program skopun tuşlarına basar:
  - Sağdaki menü düğmelerine, açılan listenin bir satırına, soldaki ölçümlere (başlığı yatay ve dikey arasında geçer) veya bir kanal adına tıklayın. Skopta olduğu gibi, menüsü açık olan kanalın adına tıklamak o kanalı kapatır.
  - Tekerlek çok işlevli düğmeyi çevirir, tekerleğe basmak düğmeye basar. Sol ve sağ sütunun üzerinde tekerlek sayfa değiştirir.
  - Skop sonucu yaklaşık bir saniyede gösterir. Tuş komutları Rigol'ün kılavuzunda yoktur; adlar [SillyScoper](https://github.com/KrizzleTech/sillyscoper) notlarından alınmıştır.
- Örnekler 12 bit yerine 8 bittir; küçük sinyallerde ve EMI ön testinde gürültü daha fazladır. Sinyal ekran yüksekliğini olabildiğince doldurmalıdır.
- 300.000 noktalık tek ölçüm 4-6 saniye, milyonlarca nokta yarım dakika veya daha uzun sürer.
- 100 MHz seçeneği açık olan skop kendini DS1104Z olarak tanıtır. Program DS1054Z yazar.

## Desteklenen Skoplar

Program tek bir DS1054Z ile denendi (yazılım 00.04.04.SP4, 100 MHz seçeneği açık). Diğer DS1000Z modelleri benzer çalışmalıdır, ancak denenmedi. DHO800/DHO900/DHO1000 serisinin ayarları özgün programdan alındı, bu sürümle onlar da denenmedi.

## Neler Denendi

- Gerçek skopta: bağlanma, ağda arama, canlı ekran, ekran görüntüsü, video, her ölçüm sekmesinde tek ölçüm ve akım sinyali olmadığı için yalnız gerilim tarafıyla Otomatik Ayar. EMI ön testi yalnız demo skopla denendi.
- Skopun kendi prob çıkışındaki 1 kHz sinyal: program 1,000 kHz ve tepeden tepeye 2,96-2,99 V, skopun kendisi 1,00 kHz ve 3,04 V gösteriyor.
- Değerleri bilinen hesaplanmış dalgalarla bütün hesaplar, 8 bit örneklerle de.
- Kopan, susan, çok yavaşlayan ve anlamsız yanıt veren bağlantılar: pencere çalışmaya devam ediyor, program toparlanıyor.

**Şebeke gerilimi, gerçek akım ve yük bu sürümle henüz ölçülmedi.** Kalibre edilmiş bir referans cihaz da kullanılmadı. Özgün programın doğruluk değerleri DHO1104 ile alındı, DS1054Z için geçerli değildir.

`rust` klasöründe `cargo test` testleri skop olmadan çalıştırır.

## Lütfen Dikkat

- Sınır kontrolleri ön testtir, akredite bir laboratuvardaki ölçümün yerini tutmaz.
- Skopun bütün kanallarının toprağı ortaktır ve şebeke toprağına bağlıdır. Şebekede yalnız diferansiyel veya izole prob kullanın.
- Cihazınızda oluşabilecek sorunların sorumluluğu size aittir.
- Bu bağımsız bir projedir, Rigol ile bağlantısı yoktur.

## Özgün Program

Fırat Deveci'nin Windows ve DHO1104 için yazdığı C# kaynak kodu bu depoda değiştirilmeden durur (`src`, `tests`, `build.ps1`). Rust programı `rust` klasöründedir.

## Lisans

GNU General Public License v3.0, bkz. [LICENSE](LICENSE). Programın içindeki Liberation Sans yazı tiplerinin [kendi lisansı](rust/assets/LiberationSans-LICENSE.txt) vardır.
