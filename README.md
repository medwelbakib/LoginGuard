# LoginGuard

Takes a webcam photo when someone enters a wrong password on your Windows PC.

- **Failed login photo:** works on the lock screen (`Win + L`).
- **Unlock notice:** after you log in, shows how many logins failed and the latest photo.
- **Away mode:** leave your PC unlocked and awake. If someone uses the keyboard, mouse or touchpad, it takes their photo.
- **Telegram alerts (optional):** sends the photos to your phone.

Nothing runs in the background while it waits for a failed login. Windows starts the program when one happens, and it closes after the photo.

## Install

You need Windows 10 or 11 (64-bit), a webcam and an admin account.

1. Click **Code > Download ZIP** and extract the ZIP.
2. Double-click `Install.bat`. It lists what it will change and asks before it starts.
3. Click **Yes** on the Windows admin prompt.

To test it, press `Win + L`, enter a wrong password, wait 5 seconds and log in.

Photos are saved in `C:\Program Files\LoginGuard\Photos`.

### Telegram alerts (optional)

Double-click `Setup-Telegram.bat` and follow the steps. You create your own bot, so photos go only to your chat.

## Away mode

1. Double-click **Away mode** on the desktop. You have 10 seconds to leave.
2. To stop, open it again or press `Win + L`. You then see a summary.

Stopping it also takes a photo of you. The camera stays off until someone touches the PC.

## Is it safe?

A program that uses the webcam and needs admin rights deserves a check. You can read all of it:

- **No ready-made `.exe`.** The installer builds the program on your PC from the code in [`src`](src), using the compiler included in Windows. It downloads nothing.
- **No keylogging.** Away mode reads only the *time* of the last input, never which keys were pressed.
- **No tracking and no server of ours.** The only internet connection is to Telegram, and only if you set it up.
- **Not hidden.** Away mode shows a tray icon, and the tasks are visible in Task Scheduler.

| It changes | Why |
| --- | --- |
| Adds `C:\Program Files\LoginGuard` | Program and photos |
| Turns on Windows logging of failed logins | This is what triggers the photo |
| Adds the task `LoginGuard` | Takes the photo. Runs as SYSTEM so it works on the lock screen |
| Adds the task `LoginGuardSend` | Sends waiting photos to Telegram, if you set it up |
| Adds the task `LoginGuardNotice` | Shows the notice after unlock |
| Adds `%LOCALAPPDATA%\LoginGuard` | Away mode photos |

Windows may warn you because the scripts are not signed. Read the code first, and run it only if you are happy with it. There is no need to turn off your antivirus.

## Privacy

- Failed login photos can be opened only by you and the PC's admins.
- Your Telegram bot token is stored in a file only you and admins can read. Photos sent to Telegram pass through its servers.
- The newest 500 photos of each type are kept, and older ones are deleted.

Use LoginGuard only on a PC you own or are allowed to manage. If other people use it, tell them about the camera. Laws about photographing people differ by country.

## Limits

- Wrong fingerprint or face attempts may not trigger a photo.
- A wrong password in a Windows admin prompt can also trigger one.
- Away mode does not notice someone who only looks at the screen.
- If there is no photo, check `log.txt` in the Photos folder, and allow desktop apps to use the camera in **Settings > Privacy & security > Camera**.

## Uninstall

Double-click `Uninstall.bat`. It removes the program and tasks, restores the logging setting, and asks if you want to delete the photos.

## License

[MIT](LICENSE)
