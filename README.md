# PhoneSync

See your Android phone's notifications on your Windows PC. You can reply, copy OTP codes, and see the phone battery.

- PC app: `dist\PhoneSync.exe` (tray app, .NET 8 WPF)
- Phone app: `dist\PhoneSync.apk` (Android 8+, plain Java, no libraries)

## Install (no build needed)

1. PC: install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (x64) if you do not have it. Then run `dist\PhoneSync.exe`. It starts in the tray.
2. Phone: copy `dist\PhoneSync.apk` to the phone and install it. Android may warn because the app is not from the Play Store.
3. Follow "Set up the phone" and "Connect" below.

## Build

| What | Command | Output |
|---|---|---|
| Phone app (signed) | `create-apk.bat` (add `-Install` to install over USB with adb) | `dist\PhoneSync.apk` |
| PC app | `build-pc.bat` | `dist\PhoneSync.exe` |

`create-apk.bat` makes a signing key in `mobile\signing\` the first time it runs.
**Back up `mobile\signing\`.** Every later APK is signed with the same key, so it installs over the old one.
If you lose the key, you must uninstall the old app before you install a new one.
Do not share or commit that folder.

Needs: Android SDK (`ANDROID_HOME`), JDK 17+ (`JAVA_HOME`), and .NET 8 SDK. Gradle is not used.

## Set up the phone

1. Install `PhoneSync.apk`.
2. Open PhoneSync and tap **Allow notification access**.
   If Android says **Restricted setting**: go to Settings › Apps › PhoneSync, tap ⋮ (top right), tap **Allow restricted settings**, then try again.
3. Tap **Let PhoneSync run in background**.
4. Optional: tap **Allow Bluetooth**. Turn on **Read SMS directly** if SMS text shows as hidden on the PC.

## Connect

- **Wi-Fi:** use the same Wi-Fi for the PC and the phone. In the PC app, open ⚙ Settings › **Pair a phone**. The PC shows a 6-digit code. Type it on the phone.
- **USB:** turn on USB debugging on the phone. On the PC, adb.exe must be installed (Android platform-tools). Choose **USB cable** in Settings.
- **Bluetooth:** pair the phone in Windows Bluetooth settings first. Choose **Bluetooth** in Settings. Pick the phone, or keep **Find automatically**.

You pair one time. After that, the PC reconnects by itself.

### How the PC finds the phone (Wi-Fi)

The PC tries all of these at the same time. The first one that answers is used:

1. The **Fixed address** in Settings, if you typed one. Normally leave it empty.
2. The **Found address**: where the phone was last found.
3. All addresses the phone reported (Wi-Fi, hotspot and others). The PC keeps up to 8.
4. The PC's gateway. When the PC uses the phone's hotspot, the gateway is the phone.
5. A search of the local network: one broadcast, then a direct question to each address (many phones ignore broadcasts).

Every connection still checks the paired keys, so a wrong device cannot pretend to be the phone.

### Bluetooth fallback

With **Connect by: Wi-Fi**, the box **If Wi-Fi fails, use Bluetooth** is on by default.
When Wi-Fi fails, the PC connects by Bluetooth. Every 60 seconds it tries Wi-Fi again and switches back when Wi-Fi works.
Both the PC and the phone must have Bluetooth on, and the phone must be paired in Windows Bluetooth settings.

## Using it

- Left-click the tray icon to open the list. Click it again, or click anywhere outside the window, to hide it. The window has no taskbar button.
- Right-click the tray icon for **Pause** and **Exit**. Use ⟳ (sync) and ⚙ (settings) in the window.
- The badge on the tray icon shows the link: green = connected, orange = connecting or pairing, red = not connected, grey = paused. It shows the unread count (up to "9+").
- **Pause** (tray menu): new notifications are not shown or saved until you click **Resume**. Notifications that came during the pause stay hidden after Resume (until the app changes them).
- **Search** box: filters the list by app name or text.
- **Group by chat:** when an app posts a new notification for each message, messages with the same app and title fold into one card. Click **▸ N earlier** to see the older ones. ✕ removes the whole group.
- **Links:** a notification with a web link shows **🔗 site name**. Click it to open the link in your browser. Only `http` and `https` links get a button.
- **Mute an app:** right-click a notification › **No popups from this app** or **Hide this app's notifications**. Unmute in Settings › Notifications › Muted apps.
- **Incoming calls:** a popup with the caller and **Answer** / **Decline** shows while the phone rings (Settings: "Show a popup for incoming calls"). Calls are not kept in the list.
- **🔔 Find my phone:** the phone rings loudly for up to 60 seconds, even on silent. Stop it with 🔕 on the PC, the **Stop** button on the phone, or by opening PhoneSync on the phone.
- **📋 Clipboard:** the 📋 button sends the PC clipboard to the phone. Settings › Clipboard can send it automatically (off by default). Phone to PC: select text and use **Share › PhoneSync**, or tap **Send clipboard to PC** in the phone app. Android does not let apps read the clipboard in the background.
- The window has a Close button only. Close hides it. You can resize it, and its size and position are saved.
- Each notification can show: **✓ Mark Read** (always first, when the app offers it), **Copy &lt;code&gt;** (OTP), **Reply**, the app's other buttons, **Copy**, and **✕** (remove from the list). Right-click a notification for more options.
- **Mark all read** marks every item read on the PC. It also presses the app's own "Mark as read" button on the phone (for example in WhatsApp).
- **Clear all** empties the list at once. It does not ask first. With **Clear also on phone** on, it also clears the notifications on the phone.
- Items you remove on the PC stay removed after a sync or reconnect. They show again only when the app changes them (for example a new message in the same chat).
- With **Read SMS directly** on, one SMS shows as one item: the Messages notification, with the full SMS text when Android hides it.
- Desktop popups are off by default. Turn them on in Settings. Click the empty part of a popup to open the window. A popup closes when you handle the same item in the window.

## Security

- The PC and phone use their own encrypted link: ECDH P-256 key exchange, ECDSA identity keys, and AES-256-GCM.
- Pairing uses a 6-digit code that is tied to both keys. The phone only trusts a PC after you type the PC's code on the phone.
- After pairing, each side only talks to the key that it pinned.
- The PC side does not prove the phone during pairing. After pairing, check that the **Phone ID** in PC Settings is the same as the **Phone ID** in the phone app.
- The phone only accepts connections from the local network and USB.
- The PC identity key is in the Windows user key store, and it cannot be exported.
- **Notification history, including OTP text, is saved as plain JSON** in `%APPDATA%\PhoneSync\history.json`. Use **Clear all** to delete it.
- `%APPDATA%\PhoneSync\hidden.json` lists removed items (ID and title only) until they go away on the phone.
- `%APPDATA%\PhoneSync\settings.json` keeps the phone's recent local addresses, the Bluetooth device ID, and the muted apps.
- Automatic clipboard sending is off by default, because copied text can be a password. Copies that password managers mark as private are never sent.

## Known limits

- **Android 15 and later hide SMS text and OTPs** from notification apps. The PC then shows "Sensitive notification content hidden". For SMS, turn on **Read SMS directly** on the phone (it sends the full text of each received SMS). OTPs from other apps (for example a bank app) can still be hidden.
- Some phones (Xiaomi, Oppo, Vivo, Huawei and others) stop background apps. Turn off battery optimisation for PhoneSync, and allow "Autostart" if the phone has it.
- Reply works for apps that offer a reply box in their notification, for example SMS, WhatsApp and Telegram.
- **Some routers put the PC and the phone in separate address ranges**, even on the same Wi-Fi. Then Wi-Fi cannot work. Example: some fiber routers have a "Secondary Address Pool" only for Windows PCs (Option 60 "MSFT 5.0"). Turn that off in the router, or use Bluetooth or USB.
- The 🔔 and 📋 buttons and call popups need the phone app from 13 Dec 2026 (version 1.0.261213.1808) or later.
- Answer and Decline for calls depend on the phone's dialer app. Not tested on all phones.
- If the PC and the phone each use their own mobile data, they cannot reach each other over the network. Use Bluetooth or USB.
