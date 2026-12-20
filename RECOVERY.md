# Recovery: if the sign-in screen misbehaves

Eye Unlock only **adds** a sign-in option. Your password and PIN options stay. In almost every
case you can just choose another option:

1. On the sign-in screen, select **Sign-in options**.
2. Pick the **key** (password) or **keypad** (PIN) icon and sign in as usual.
3. If Eye unlock was the problem, turn its tile off: run `C:\Program Files\EyeUnlock\scripts\disable-tile.cmd`
   as administrator, or uninstall with `scripts\uninstall.ps1`.

The rest of this page is for the rare case where the sign-in screen itself won't work
(blank screen, screen that keeps restarting, no way to type a password).

## Before you test on your real PC

- **Get your BitLocker recovery key** if the drive is encrypted (many laptops turn on "Device encryption"
  by themselves). Without it you can't use the recovery console below. For a Microsoft account it's at
  https://aka.ms/myrecoverykey. Write it down or keep it on another device.
- Test everything in a **virtual machine with a snapshot** first (see README).

## Option A: the kill-switch file (quickest)

The tile checks for a file named `EyeUnlock.disable` in the root of the Windows drive. If it's there,
the tile doesn't load its sign-in option at all.

1. Get to the recovery console: on the sign-in screen hold **Shift** and choose **Power > Restart**.
   (If Windows won't start at all, it opens the recovery screen by itself after 2 failed starts.)
2. **Troubleshoot > Advanced options > Command Prompt.** Enter your BitLocker recovery key if asked.
3. Find the Windows drive; in the recovery console it's often **D:**, not C:.
   ```
   dir C:\Windows
   dir D:\Windows
   ```
4. Create the file on that drive (here D:):
   ```
   type nul > D:\EyeUnlock.disable
   ```
5. Type `exit`, choose **Continue**, and sign in with your password.
6. Uninstall or fix Eye Unlock, then delete `C:\EyeUnlock.disable`.

## Option B: remove the tile's registration from the recovery console

Use this if Option A didn't help (for example if the DLL itself fails to load).

```
reg load HKLM\OFFLINE D:\Windows\System32\config\SOFTWARE
reg delete "HKLM\OFFLINE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{68CBE292-8721-45FA-852C-3B2A9B821F27}" /f
reg unload HKLM\OFFLINE
```
(Replace `D:` with the Windows drive you found in step 3.) Restart and sign in with your password.

## Option C: Safe Mode

From the recovery screen: **Troubleshoot > Advanced options > Startup Settings > Restart**, then press **4**.
Sign in with your password and run `C:\Program Files\EyeUnlock\scripts\disable-tile.cmd` as administrator.
(Windows may or may not load extra sign-in tiles in Safe Mode; if Safe Mode's sign-in also fails, use Option A or B.)

## Other problems

| What you see | What to do |
|---|---|
| "Windows didn't accept the saved password" | You changed your Windows password. Sign in with it, open Eye Unlock Setup > Windows password, and save the new one. Eye unlock pauses itself after a refusal so it never locks your account with repeated bad tries. |
| "Eye unlock is paused after several unrecognised faces" | Sign in with your password. It resumes on its own after 15 minutes, or press "Resume" in Setup > Settings. |
| "The camera isn't available" | Another app may hold the camera, or camera access is off (Settings > Privacy & security > Camera). Logs: `C:\ProgramData\EyeUnlock\logs`. |
| No Eye unlock option at all | Check the service is running (`Get-Service EyeUnlockSvc`), the password is saved in Setup, and the tile is registered (`install.ps1 -EnableSignInTile`). If you sign in with a Microsoft account, turn off Settings > Accounts > Sign-in options > "For improved security, only allow Windows Hello sign-in for Microsoft accounts on this device". |
