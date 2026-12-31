<div align="center">

<img src="docs/images/logo.svg" width="88" alt="">

# PhoneSync

**Your Android phone's notifications, on your Windows PC.**

Reply to messages, copy login codes, answer calls and send files, without picking up your phone.<br>
No account. No cloud. Just your phone and your PC.

[![Latest release](https://img.shields.io/github/v/release/sarfraznawaz2005/PhoneSync?color=2563eb)](https://github.com/sarfraznawaz2005/PhoneSync/releases/latest)
[![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-2563eb)](#get-started)
[![Android 8 or later](https://img.shields.io/badge/Android-8%2B-16a34a)](#get-started)
[![MIT license](https://img.shields.io/badge/license-MIT-2563eb)](LICENSE)

### Download: [Windows app](https://github.com/sarfraznawaz2005/PhoneSync/releases/latest/download/PhoneSync.exe) · [Android app](https://github.com/sarfraznawaz2005/PhoneSync/releases/latest/download/PhoneSync.apk)

[Get started](#get-started) · [Questions](#questions) · [Full guide](docs/GUIDE.md)

<img src="docs/images/phonesync.png" width="760" alt="PhoneSync on Windows: a WhatsApp reply being typed, a login code ready to copy, and popups for an incoming call and a text message">

</div>

## Why PhoneSync?

- **Stay on your PC.** Messages, codes and calls come to you, so you don't have to reach for your phone and lose your focus.
- **Your data stays with you.** The phone and the PC talk directly over an encrypted link. No PhoneSync server sits in between.
- **It keeps itself connected.** Use Wi-Fi, Bluetooth or a USB cable. Pair once, and it reconnects by itself. If Wi-Fi fails, it can switch to Bluetooth and back.
- **It stays out of the way.** PhoneSync lives in the tray. Click to open it, and click anywhere else to hide it.

## What you can do

| | |
|---|---|
| **Reply from your keyboard** | Answer WhatsApp, Telegram, SMS and any other app that offers a reply in its notification. |
| **Copy login codes** | One-time codes get their own button. One click, and the code is ready to paste. |
| **Handle calls** | See who is calling, then answer or decline from the PC. |
| **Send files and apps** | Drop files on the window to save them on the phone. Drop an `.apk` to install it. |
| **See and control the phone screen** | Use your phone in a window, with your mouse and keyboard. |
| **Find your phone** | Make it ring loudly, even when it is on silent. |
| **Share the clipboard** | Send copied text from PC to phone, or from phone to PC. |
| **Check and set the phone** | See its battery and free storage, and switch between ring, vibrate and silent. |
| **Cut the noise** | Mute an app, or ignore one chat for good. Look back at the last 500 notifications. |

| Send files by dropping them on the window | Follows your Windows light or dark theme |
| --- | --- |
| ![Sending a zip file to the phone, with the progress shown](docs/images/send-file.png) | ![PhoneSync in the dark theme](docs/images/dark.png) |

## Get started

**You need** 64-bit Windows 10 (version 2004 or later) or Windows 11, the free [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0), and a phone with Android 8 or later.

1. **On the PC:** download [PhoneSync.exe](https://github.com/sarfraznawaz2005/PhoneSync/releases/latest/download/PhoneSync.exe), put it in a folder of your own and start it. It opens in the tray, next to the clock.
2. **On the phone:** download and install [PhoneSync.apk](https://github.com/sarfraznawaz2005/PhoneSync/releases/latest/download/PhoneSync.apk). Open it and tap the numbered buttons to give it access.
3. **Pair them:** connect both to the same Wi-Fi. On the PC, click the tray icon, then **⚙ Settings › Pair a phone**. Type the 6-digit code on the phone.

That's it. New notifications now show on your PC. To get popups for them too, turn on **Show desktop popups** in Settings.

> [!NOTE]
> **Windows or Android shows a warning?** The PC app is not signed and the phone app is not in the Play Store, so both may warn you. On Windows, choose **More info**, then **Run anyway**.
>
> **Android says "Restricted setting"?** Open Settings › Apps › PhoneSync, tap **⋮**, then **Allow restricted settings**, and try again.

No shared Wi-Fi? See how to connect by [Bluetooth or USB](docs/GUIDE.md#connect).

## Questions

**Does it send my notifications anywhere?**
Only from your phone to your paired PC, encrypted with AES-256. The phone accepts connections only from your local network, Bluetooth or USB.

**What does it save on my PC?**
Your notifications, including codes, as ordinary files that are not encrypted, in `%APPDATA%\PhoneSync`. The guide lists [each file and how to clear it](docs/GUIDE.md#security).

**Why is the text of some messages hidden?**
Android 15 and later hide texts with codes from apps like this one. For SMS, turn on **Read SMS directly** in the phone app. Codes from other apps can stay hidden.

**Why does it stop after a while?**
Some phones, such as Xiaomi, Oppo, Vivo and Huawei, close background apps. Turn off battery optimisation for PhoneSync, and allow **Autostart** if your phone has it.

**Is it free?**
Yes. PhoneSync is open source under the MIT license.

**Do I need to root my phone?**
No. You need USB or wireless debugging only for the USB connection and the phone screen.

**How does the phone screen work?**
It uses [scrcpy](https://github.com/Genymobile/scrcpy), a free, open source tool. PhoneSync asks before it downloads it the first time.

**iPhone, Mac or Linux?**
No. PhoneSync works with Android phones and Windows PCs.

## Learn more

- [Full guide](docs/GUIDE.md): every button and setting, connection help, security details and known limits
- [Build it yourself](docs/GUIDE.md#build-it-yourself): `build-pc.bat` makes the PC app, `create-apk.bat` makes the phone app
- [Releases](https://github.com/sarfraznawaz2005/PhoneSync/releases): what's new in each version

Found a bug or have an idea? [Open an issue](https://github.com/sarfraznawaz2005/PhoneSync/issues). If PhoneSync is useful to you, **a star helps other people find it**.

## License

[MIT](LICENSE)
