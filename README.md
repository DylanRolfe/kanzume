<img src="assets/icon-256.png" width="96" alt="Kanzume icon">

# Kanzume

Block Instagram, Snapchat, TikTok and YouTube on your Windows PC until a timer you set runs out.

**[Download for Windows](../../releases/latest)** (free, no account) or read the [install guide](docs/INSTALL.md).

*Kanzume* (缶詰, "kahn-zoo-meh") is Japanese for "canned". It's also the word for shutting a writer in a hotel room until the manuscript is finished. This does that to your browser.

> **There is no cancel button.** Once a block starts, you can't stop or shorten it from the app. The longest block is 24 hours. Try a 2-minute block first, and don't block anything you'll need for work, school or an emergency.

## Walkthrough

### 1. Pick how long

Kanzume opens on one sentence. The underlined part is your time.

<img src="assets/1-set.png" width="300" alt="Window reading: Block it all for 2 hours. Free again at a set time. Block button.">

### 2. Change the time

Click the underlined time and type a new one, such as `45 min`, `1h 30m`, `1:30` or `3 hours`. Press Enter to keep it or Esc to go back. You can also scroll over the time to move it up and down.

<img src="assets/2-edit.png" width="300" alt="The time being typed as 1 hour 30 minutes">

### 3. Confirm

Press **Block**. Kanzume tells you exactly what you're agreeing to. This is your last chance to back out.

<img src="assets/3-confirm.png" width="300" alt="Window reading: No undo for 1 hour 30 minutes, with Yes, block and Go back buttons">

### 4. Get on with it

The window turns dark and counts down. You can close it, because the block keeps running without it. If a site was already open, restart your browser.

<img src="assets/4-locked.png" width="300" alt="Dark window reading: 1 hour 24 minutes to go">

When the time is up, everything comes back by itself.

## How it works

- A background task running as the Windows SYSTEM account adds the sites to your hosts file. It also sets the `URLBlocklist` policy for Chrome, Edge and Brave, so those browsers may say "Managed by your organization" during a block.
- During a block it keeps the hosts file from being edited, and limits admin accounts to read-only access to its own files and task.
- The timer uses the PC's uptime, so changing the clock doesn't help. Restarting doesn't end the block, and time spent switched off counts.
- When the timer ends, it removes everything it added and leaves your other settings alone.

It makes no network requests and collects no data.

## Limits

- It makes quitting hard, not impossible. Someone with admin rights and enough know-how can get around it.
- A VPN or proxy may get around it in some browsers.
- It covers this PC only, not your phone.
- YouTube videos embedded in other sites stop working too.

## Build it yourself

You don't need to install anything. The build uses the C# compiler that comes with 64-bit Windows 10 and 11. Run these in the project folder:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
powershell -ExecutionPolicy Bypass -File tests\test.ps1
```

The app is built to `dist\Kanzume.exe`. The tests use dummy files and don't block anything.

To block different sites, edit `Sites` and `HostNames` near the top of [`src/Kanzume.cs`](src/Kanzume.cs).

## License

[MIT](LICENSE)

Kanzume isn't affiliated with Instagram, Snapchat, TikTok or YouTube.
