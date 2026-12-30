# Install Kanzume

You need a 64-bit Windows 10 or 11 PC and an account that can approve admin prompts.

## Install

1. Open the [latest release](../../../releases/latest) and download `Kanzume.exe`.
2. Double-click the file.
3. If Windows says "Windows protected your PC", see [below](#windows-protected-your-pc).
4. Click **OK**, then **Yes** on the admin prompt. You only do this once.
5. Kanzume opens. You can delete the downloaded file, because the app now lives in `C:\Program Files\Kanzume`.

To keep it handy, right-click its taskbar icon and choose **Pin to taskbar**. It's also in the Start menu.

**Do a 2-minute block first.** Check that the sites stop working and come back before you start a long one.

## "Windows protected your PC"

Windows shows this for apps that aren't signed with a paid certificate, and Kanzume isn't. If you're happy to continue, click **More info**, then **Run anyway**.

You don't have to take the download on trust:

- **Check the file.** Run `Get-FileHash .\Kanzume.exe` in PowerShell and compare the result with the SHA-256 on the release page.
- **Build it yourself.** It takes one command. See the [README](../README.md#build-it-yourself).

Some work and school PCs block unsigned apps completely.

## Why it needs admin approval

Kanzume changes the Windows hosts file and browser policies, and ordinary apps can't do that. The approval sets up a background task that makes those changes. After that, starting a block needs no prompt.

## Update

Download the new version and open it. It offers to update the one you have. You can't update during a block.

## Uninstall

Go to **Settings > Apps > Installed apps**, find Kanzume and choose **Uninstall**. You can't uninstall during a block.

## Something's wrong

**A site still opens during a block.** Close your browser completely and open it again. If you use a VPN or proxy, turn it off.

**Sites are still blocked after the timer ended.**

1. Restart your browser, then your PC. Kanzume cleans up when Windows starts.
2. If that doesn't help, open Notepad as administrator and open `C:\Windows\System32\drivers\etc\hosts`. Delete everything from `# BEGIN Kanzume` to `# END Kanzume`, then save.

**The block doesn't start.** Restart your PC and try again. If it still fails, your antivirus may be protecting the hosts file.
