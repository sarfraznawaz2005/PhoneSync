# PhoneSync guide

Every feature, setting and known limit. New here? Start with the [README](../README.md).

- [Set up the phone](#set-up-the-phone)
- [Connect](#connect)
- [Using it](#using-it)
- [Security](#security)
- [Known limits](#known-limits)
- [Build it yourself](#build-it-yourself)

## Set up the phone

1. Install `PhoneSync.apk`.
2. Open PhoneSync and tap **Allow notification access**.
   If Android says **Restricted setting**: go to Settings › Apps › PhoneSync, tap ⋮ (top right), tap **Allow restricted settings**, then try again.
3. If the buttons show, tap **Allow PhoneSync to show notifications** and **Let PhoneSync run in background**.
4. Optional: tap **Allow Bluetooth**. Turn on **Read SMS directly** if SMS text shows as hidden on the PC.
5. The first time you install an app from the PC, Android asks you to allow **Install unknown apps** for PhoneSync. Allow it.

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

### Window and tray

- Left-click the tray icon to open the list. Click it again, press **Esc**, or click anywhere outside the window to hide it. The window has no taskbar button and no title bar.
- Drag the header (phone name area) to move the window. Drag an edge to resize it. Its size and position are saved.
- Right-click the tray icon for **Pause** and **Exit**.
- **Tray icon colour:** pink with a dot = unread notifications, green = connected, orange = connecting or not connected, grey = paused. A red X means that the PC cannot reach the phone. The tooltip shows the unread count.
- **Header:** first line = phone name and the link type (**Wi-Fi**, **Bluetooth** or **USB**). Second line = battery and free storage, with the buttons on the right. Point at the storage text to see the total size and the Android version. When the phone is not connected, the second line shows the connection status instead.
- **Pause** (tray menu): new notifications are not shown or saved until you click **Resume**. Notifications that came during the pause stay hidden after Resume (until the app changes them).
- Short status messages ("Syncing…", "Clipboard sent"…) show in a dark box at the bottom of the list and fade away after 5 seconds.

### Header buttons

| Button | What it does |
|---|---|
| ⟳ Sync | Reads all notifications from the phone again. |
| 🕘 History | Shows the last 500 notifications received, newest first, also those you cleared. Click again to go back. History is read-only (right-click › Copy text). |
| 🔊 Ringer | Menu: **Ring**, **Vibrate**, **Silent**. The icon shows the phone's current mode, also when you change it on the phone. |
| 🔔 Find my phone | The phone rings loudly for up to 60 seconds, even on silent. Stop it with 🔕 on the PC, the **Stop** button on the phone, or by opening PhoneSync on the phone. |
| 📋 Clipboard | Sends the PC clipboard to the phone. |
| 📱 Phone screen | Shows the phone screen in a window on the PC (see **Phone screen** below). |
| ⚙ Settings | Opens Settings. |

### Notifications

- **Group by chat:** when an app posts a new notification for each message, messages with the same app and title fold into one card. Click **▸ N earlier** to see the older ones. ✕ removes the whole group.
- Each notification can show: **✓ Mark Read** (always first, when the app offers it), **Copy &lt;code&gt;** (OTP), **Reply**, the app's other buttons, **Copy**, and **✕** (remove from the list).
- **Links:** a notification with a web link shows **🔗 site name**. Click it to open the link in your browser. Only `http` and `https` links get a button.
- **Right-click a notification** for: Copy text, Mark as unread, Remove from list, Remove here and on phone, **No popups from this app**, **Hide this app's notifications**, and **Ignore "…" from … in future**.
- **Ignore in future:** notifications from the same app with the same title (or, with no title, the same text) are never shown again: no list entry, no popup, no history. On a chat card this ignores the whole chat. Incoming calls are never ignored.
- **Undo mute or ignore:** Settings › Notifications › **Muted apps** (Unmute) or **Ignored notifications** (Remove). Matching notifications still on the phone come back after a sync.
- Footer buttons:
  - **✓ Mark All Read**: marks every item read on the PC. It also presses the app's own "Mark as read" button on the phone (for example in WhatsApp).
  - **🗑 Clear All**: empties the list at once. It does not ask first. With **Clear also on phone** on, it also clears the notifications on the phone.
  - **🧹 Read & Clear**: does both: Mark All Read, then Clear All.
- Items you remove on the PC stay removed after a sync or reconnect. They show again only when the app changes them (for example a new message in the same chat).
- With **Read SMS directly** on, one SMS shows as one item: the Messages notification, with the full SMS text when Android hides it.
- **Incoming calls:** a popup with the caller and **Answer** / **Decline** shows while the phone rings (Settings: "Show a popup for incoming calls"). Calls are not kept in the list.
- Desktop popups are off by default. Turn them on in Settings. Click the empty part of a popup to open the window. A popup closes when you handle the same item in the window.

### Send files and apps to the phone

Drag files from Explorer and drop them on the PhoneSync window. Works over Wi-Fi, Bluetooth and USB (no USB debugging needed).

- **One `.apk` file:** it is installed on the phone. The phone shows the Android install screen (or a notification "Install …?"). You always tap **Install** yourself. Limit: 1 GB.
- **Other files** (or several files at once): they are saved in the phone's **Downloads** folder. The phone shows a notification; tap it to open the file. Limit: 2 GB per file.
- To save an `.apk` without installing it, drop it together with another file, or zip it.
- Each file is checked with SHA-256. A damaged file is not installed or kept.
- Bluetooth is slow: a 50 MB file can take several minutes.
- Tip: the window stays open while you hold the mouse button down outside it, so you can start dragging in Explorer and drop on the window.

### Phone screen

Click the phone button in the window header. PhoneSync shows the phone screen in a window, and you control the phone with the mouse and keyboard.

- It uses [scrcpy](https://github.com/Genymobile/scrcpy) (free, open source). If scrcpy is not on the PC, PhoneSync asks, then downloads a fixed version from the official GitHub page to `%LOCALAPPDATA%\PhoneSync\scrcpy`. It checks the SHA-256 checksum before it uses the file.
- Choose **USB cable** or **Wi-Fi** in the window or in ⚙ Settings › **Phone screen**.
- If something is missing, the window shows only the steps that are left. For example: turn on USB debugging, or tap Allow on the phone.
- **USB:** turn on Developer options and USB debugging on the phone.
- **Wi-Fi** (Android 11+): turn on Wireless debugging, then pair one time with the 6-digit code from *Wireless debugging › Pair device with pairing code*.
- **Xiaomi, Redmi, POCO:** also turn on *USB debugging (Security settings)*, then restart the phone. Without it you cannot control the phone.
- The phone app does not need new permissions.
- While the screen is shown, the phone stays awake (up to 30 minutes without use). Closing the window turns the phone screen off, so it locks. **Alt+P** in the window presses the phone's power button (lock or wake).
- The PIN/password screen and some apps (banks) show black: Android blocks them from screen capture. Typing still works: type the PIN and press Enter.

### Clipboard

- Settings › Clipboard can send the PC clipboard automatically (off by default).
- Phone to PC: select text and use **Share › PhoneSync**, or tap **Send clipboard to PC** in the phone app. Android does not let apps read the clipboard in the background.

### Sample notifications (layout check)

Exit PhoneSync from the tray, then run `dist\PhoneSync.exe --demo` to add 20 sample notifications. They are added to your own list. They are not saved and go away on restart or with **Clear All**. Do not use Reply or Mark Read on them: those actions are sent to the phone.

## Security

- The PC and phone use their own encrypted link: ECDH P-256 key exchange, ECDSA identity keys, and AES-256-GCM.
- Pairing uses a 6-digit code that is tied to both keys. The phone only trusts a PC after you type the PC's code on the phone.
- After pairing, each side only talks to the key that it pinned.
- The PC side does not prove the phone during pairing. After pairing, check that the **Phone ID** in PC Settings is the same as the **Phone ID** in the phone app.
- The phone only accepts connections from the local network and USB.
- The PC identity key is in the Windows user key store, and it cannot be exported.
- **Notification history, including OTP text, is saved as plain JSON** in `%APPDATA%\PhoneSync\history.json`. Use **Clear all** to delete it.
- `%APPDATA%\PhoneSync\recent.json` keeps the History (last 500 notifications, also plain JSON, also OTP text). It is not deleted by **Clear all**. Delete the file to clear History.
- `%APPDATA%\PhoneSync\hidden.json` lists removed items (ID and title only) until they go away on the phone.
- `%APPDATA%\PhoneSync\settings.json` keeps the phone's recent local addresses, the Bluetooth device ID, the muted apps, and the ignore rules.
- Files and apps from the PC are accepted only from a paired PC, over the encrypted link. The phone app has the `REQUEST_INSTALL_PACKAGES` permission, but Android always asks you to tap **Install**.
- The phone app has `ACCESS_NOTIFICATION_POLICY` for the ringer: Android counts Silent as a Do Not Disturb change.
- Automatic clipboard sending is off by default, because copied text can be a password. Copies that password managers mark as private are never sent.

## Known limits

- **Android 15 and later hide SMS text and OTPs** from notification apps. The PC then shows "Sensitive notification content hidden". For SMS, turn on **Read SMS directly** on the phone (it sends the full text of each received SMS). OTPs from other apps (for example a bank app) can still be hidden.
- Some phones (Xiaomi, Oppo, Vivo, Huawei and others) stop background apps. Turn off battery optimisation for PhoneSync, and allow "Autostart" if the phone has it.
- Reply works for apps that offer a reply box in their notification, for example SMS, WhatsApp and Telegram.
- **Some routers put the PC and the phone in separate address ranges**, even on the same Wi-Fi. Then Wi-Fi cannot work. Example: some fiber routers have a "Secondary Address Pool" only for Windows PCs (Option 60 "MSFT 5.0"). Turn that off in the router, or use Bluetooth or USB.
- The 🔔 and 📋 buttons and call popups need the phone app from 13 Dec 2026 (version 1.0.261213.1808) or later.
- The 🔊 ringer button, app install and file sending need the phone app version 1.0.261213.2356 or later. With an older phone app, the ringer button is hidden and a dropped file shows "Update the phone app first".
- **Silent** needs Do Not Disturb access. Apps with notification access normally have it. If the PC says "Allow Do Not Disturb access", turn it on in phone Settings › Notifications › Do Not Disturb access.
- Android may turn **Silent** into Do Not Disturb and keep the real ringer as before. PhoneSync goes Vibrate → Ring → Silent to avoid this, but some phones can still differ.
- On Android 8 and 9, files from the PC go to PhoneSync's own folder (`Android/data/com.phonesync.app/files/Download`) and cannot be opened from the notification.
- Answer and Decline for calls depend on the phone's dialer app. Not tested on all phones.
- If the PC and the phone each use their own mobile data, they cannot reach each other over the network. Use Bluetooth or USB.

## Build it yourself

| What | Command | Output |
|---|---|---|
| Phone app (signed) | `create-apk.bat` (add `-Install` to install over USB with adb) | `dist\PhoneSync.apk` |
| PC app | `build-pc.bat` | `dist\PhoneSync.exe` |

`create-apk.bat` makes a signing key in `mobile\signing\` the first time it runs.
**Back up `mobile\signing\`.** Every later APK is signed with the same key, so it installs over the old one.
If you lose the key, you must uninstall the old app before you install a new one.
Do not share or commit that folder.

Needs: Android SDK (`ANDROID_HOME`), JDK 17+ (`JAVA_HOME`), and .NET 8 SDK. Gradle is not used.

### Releasing a version (for maintainers)

- `push.bat` commits and pushes. Claude Code writes the commit message when it is installed.
- `release.bat` asks for the version, builds and checks both apps, writes the notes from the commits, updates `dist`, and publishes the release on GitHub. It needs `gh auth login` once. Or give the number: `release.bat 1.0.0`. The phone app is built again only when its code changed. Then the script stops if the signing key is missing or different, because phones could not update.
