# RemoteSpike

The trial before plan 55 (手機遙控, a phone as a remote). Not part of the program, its solution or its release zips. It answers
six questions on a real PC with a real Android phone; `docs/REVIEW_NOTES.md`, entries 251 and 252, say why.

## Build

On Windows, from the repository's folder:

```bash
dotnet publish tools/RemoteSpike -c Release -r win-x64 --self-contained false -o RemoteSpike
```

`RemoteSpike.exe --check` tests it without a phone and without the network (CI runs this).

## Run

Before: the PC and the phone on the same home network; Chrome on the phone; two ordinary programs open on the PC; Chrome on the
PC with a YouTube playlist. Start it normally, not as administrator.

1. Open `RemoteSpike.exe`. It says what it will do and waits for Enter. Then Windows' firewall may ask: allow *private* networks only.
2. On the phone, open the address it shows. Chrome warns about the certificate: *Advanced*, then *Proceed*.
3. Type the six digits from the console.
4. Press **1**, **2**, **3** and **4** on the phone, one after the other, each when the one before says it is done. Both screens say what to do.
   - **1** the phone: allow the clipboard if Chrome asks.
   - **2** input: click the small window; open PowerShell as administrator and click in it; Win+L and sign in again.
   - **3** windows: four times, a click on one of two programs' windows.
   - **4** YouTube: play a video, click another program; later go back to the video and click an empty place under it.
5. Try the touchpad area and the text box by hand.
6. **Install this PC's certificate on the phone** (the owner's choice of 2027-01-01):
   - get the file: the link on the page, or by cable from `%LOCALAPPDATA%\RemoteSpike\RemoteSpike-ca.crt` (by cable nobody on the network can swap it);
   - on the phone: Settings ▸ Security ▸ Encryption & credentials ▸ Install a certificate ▸ *CA certificate* (the names differ by phone);
   - compare the SHA-256 fingerprint in the phone's list of user certificates with the console's. **If it differs, remove it at once;**
   - close Chrome fully, open the address again: no warning should come. Press **1** again; this second R1 line is the one that counts.
7. Chrome's menu ▸ *Add to Home screen*, open the page from there, and press **1** again (`standalone` tells whether it opened as an app).
8. Press Enter in the console and copy the block of lines that begin with `R`.

Run it a second time: nothing should have to be installed again while the PC keeps its address.

## What it does and does not

- It listens on the PC's private addresses only, on port 47800, from that Enter until the one that ends it. One phone at a time.
- Nothing from a phone is taken before the number. A number works once; three times five wrong ones end it.
- It sends input only into windows of the PC's own level. The one exception is test 2: a single `x`, without Enter, into the
  administrator window you opened for it, to see what Windows does.
- The lines hold yes, no, numbers and program kinds: no titles, texts, names or addresses.
- **Whoever is on the same network and can change its traffic could get in while you accept Chrome's warning, or if you install a certificate whose fingerprint differs.** Run it at home only.

## Afterwards

**On the phone, remove the certificate** (user certificates in the same settings). Its signing key was destroyed when it was made, so it can vouch for nothing but this PC.

On the PC it leaves two things: the folder `%LOCALAPPDATA%\RemoteSpike` (its certificates, the key protected for your Windows account) and the firewall's
answer, *RemoteSpike* under Windows Defender Firewall ▸ Allowed apps. Both can be deleted.
