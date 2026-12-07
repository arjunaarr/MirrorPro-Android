#  Mirror Pro — by Arrafi
<img width="840" height="520" alt="image" src="https://github.com/user-attachments/assets/617ef8f6-88d0-436d-94e1-0fbf0351801d" />

**Mirror Pro** adalah aplikasi desktop Windows berbasis **WPF (.NET 8)** dengan antarmuka **macOS Liquid Glass** yang dibuat oleh **Arrafi** untuk mengontrol **scrcpy** dan **ADB** secara praktis tanpa perlu mengetik perintah di terminal.

---

##  Mengapa Menggunakan `scrcpy` sebagai Engine?

Mirror Pro dibangun di atas **[scrcpy](https://github.com/Genymobile/scrcpy)** sebagai *core engine* mirroring-nya, dengan alasan:
- **Latency Sangat Rendah:** Menggunakan *hardware encoder* Android (`MediaCodec`) dan *hardware decoder* GPU PC (`D3D11VA`), sehingga mulus untuk gaming 60–120 FPS.
- **Ringan & Tanpa Aplikasi Permanen di HP:** Hanya menjalankan server sementara via ADB saat mirroring aktif.
- **100% Gratis & Open-Source:** Tanpa watermark, tanpa iklan, dan tanpa batasan resolusi/FPS.

**Peran Mirror Pro** adalah membungkus kekuatan `scrcpy` ke dalam antarmuka grafis modern agar kamu bisa mengatur preset, codec, audio mode, rekaman, dan screenshot dalam 1 klik tanpa mengetik perintah CMD.

---

##  Fitur Utama

- **macOS Liquid Glass UI**  
  Tampilan gelap modern dengan kartu kaca transparan, *traffic-light window controls*, *segmented control*, dan *iOS-style toggle switches*.
- **Auto-Detect Perangkat ADB**  
  Mendeteksi perangkat Android yang terhubung via USB secara otomatis di background dan menargetkan serial perangkat (`-s <serial>`) secara akurat.
- **Streaming Presets & Auto-Save**  
  Tersedia preset **Gaming**, **Streaming**, **Low Latency**, dan **Custom**. Semua pengaturan otomatis tersimpan ke `settings.json`.
- **Seamless Single-Window Recording**  
  - Jika mirroring sedang aktif, menekan **Switch to Record** akan menutup jendela mirror lama dan membuka 1 jendela rekaman (tidak dobel).
  - Saat **Stop Recording**, file MP4/MKV ditutup secara *graceful* agar tidak korup (otomatis menggunakan `--audio-codec=aac` untuk `.mp4`), lalu otomatis melanjutkan sesi mirroring sebelumnya.
- **Audio Mode Fleksibel**  
  Mendukung **Playback Capture** (`--audio-source=playback`, cocok untuk perangkat Root + modul XAudioCapture), **Playback + Speaker HP** (`--audio-dup`), **Default Output**, dan **Mute PC Audio** (`--no-audio`).
- **One-Click Screenshot & Console Log**  
  Ambil screenshot langsung ke Desktop dan pantau output `scrcpy` secara real-time di tab **Console**.
- **Auto-Reconnect & Session Timer**  
  Opsi sambung ulang otomatis jika koneksi USB terputus, dilengkapi penghitung durasi sesi/rekaman.

---

## 📁 Struktur Folder

```text
MirroringApp/
├── MirroringApp.exe       # Aplikasi utama (siap dijalankan)
├── scrcpy/                # Binary scrcpy & adb
└── src/                   # Source code WPF (.NET 8)
    ├── MirroringApp.csproj
    ├── App.xaml
    ├── App.xaml.cs
    ├── MainWindow.xaml
    └── MainWindow.xaml.cs
```

---

##  Persyaratan & Cara Menjalankan

### Menjalankan Langsung
1. Pastikan **.NET 8.0 Desktop Runtime (Windows)** sudah terpasang.
2. Aktifkan **USB Debugging** di HP Android dan hubungkan ke PC via kabel USB.
3. Jalankan `MirroringApp.exe`.

### Build dari Source Code
```powershell
cd src
dotnet build -c Release
```
Hasil build (`MirroringApp.exe`) akan otomatis keluar ke folder utama `MirroringApp/`.

---

## 📝 Catatan Audio (Untuk Game dengan Voice Chat)
Pada Android non-root, mengaktifkan mic in-game (seperti PUBG Mobile) dapat membuat sistem memblokir *audio capture* ke PC. Untuk perangkat **Root (Magisk / LSPosed)**, gunakan modul seperti **XAudioCapture** dengan **Audio Mode: `Playback Capture`** agar audio game tetap masuk ke headset PC saat mic aktif.
