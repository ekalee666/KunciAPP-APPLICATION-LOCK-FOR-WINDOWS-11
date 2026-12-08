# KunciApp

Aplikasi desktop Windows pribadi (C# WPF `.NET 10`) untuk mengunci aplikasi dan game pilihan menggunakan kata sandi utama.

## Fitur Utama

- **Kunci Aplikasi & Game**: Memantau proses secara otomatis dan meminta kata sandi sebelum aplikasi/game yang dikunci dapat digunakan.
- **Keamanan Kata Sandi**: Hashing PBKDF2-SHA256 (120.000 iterasi + salt acak) dan jeda keamanan setelah beberapa kali salah sandi.
- **System Tray**: Berjalan ringan di latar belakang dengan menu cepat di System Tray.
- **Auto-Relock & Auto-Start**: Mendukung penguncian ulang otomatis berdasarkan timer serta opsi jalan otomatis saat Windows menyala.
- **Proteksi Proses Sistem**: Mencegah proses penting Windows terkunci secara tidak sengaja.

## Cara Menjalankan dari Source

Prasyarat: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (Windows).

```powershell
dotnet build KunciApp.sln -c Release
dotnet test KunciApp.sln -c Release
dotnet run --project KunciApp\KunciApp.csproj -c Release
```
