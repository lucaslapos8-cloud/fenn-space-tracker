# Space Tracker for Fenn

You had 80 GB free, and now it's 40. **What was that?** Space Tracker shows what
*grew*, not just what is big: since yesterday, in the last week, or since any moment
you pick.

## What it does

- **Bubble map:** everything that grew is a bubble, the bigger the more. Click one to
  see what it is, double-click to look inside, click the middle to go back. Arrows lead
  to the biggest parts of it. What got smaller is green.
- **System files too:** the page file, hibernation, Windows Update, restore points.
  What only an administrator can see is worked out from the free space and shown as
  *Hidden by Windows*.
- **Clear names:** "Windows Update downloads" or "Discord" instead of long paths.
- **The real change:** the big number is the free space then minus the free space now. What
  was made and deleted in between doesn't count.
- **Free space over time:** a line under the map. Drag along it to any moment, and the
  bubbles show what grew since then.
- **Timeline:** the same as a line through time. Each bubble sits at the moment it came or
  went: a film yesterday at 16:21, an update last night, something you deleted. What
  happened at nearly the same time shares a bubble with a number: point at it and it opens.
  Click one to see which files it was, or jump to it on the map.
- **All files** shows everything on the drive instead, by size.
- **A word from the island** when a lot went away in a day (5, 10, 20 or 50 GB, or never).
- **Your colours:** by default the map looks like your Fenn, with its accent colour, dark or
  light, and follows when you change them. The palette button has more: Nebula, Ocean,
  Forest, Sunset, Rose, Graphite or a colour of your own, the background (dark, light,
  black), the glow, and bubbles coloured by kind of file or like the theme.
- **The Recycle Bin with real names:** what a file was called, where it was and when it
  was deleted, instead of `$R1TYBRD.zip`.
- **Delete what you don't need,** always with a question first, and always through the
  Recycle Bin. The space comes back when you empty it.

## What it won't delete

Windows, installed programs, other people's folders and your main folders (Documents,
Downloads, AppData and so on) have no Delete button. For those it opens the right place
in Windows instead: its own cleanup, *Installed apps*, memory or power settings.
Folders apps keep for themselves can be deleted, with a warning.

**Look twice before you say yes.** Deleting can lose data or make a program stop working,
and an emptied bin can't be restored. You decide, at your own risk; see [LICENSE](LICENSE).

## Good to know

- The free space of the last weeks is known from the first day on: Windows writes it down
  itself, about once an hour while the PC runs (in the log of its file system).
- *Which* files changed is only exact from the day you install it. For the time before, new
  files go by their dates, and the rest is shown as *Deleted since then* or *Older files
  that grew*.
- A look at a drive with a million files takes about 5 to 10 seconds, every 3 hours by
  default, in Windows' background mode and never during full-screen games or films.
- Only drive C: is watched unless you switch on *All built-in drives*. The others are then left
  alone completely, and the map doesn't offer them.
- Hard disks can take a few minutes, and you can hear it. A drive that needs longer than 40 seconds is looked at
  once a day only.
- A snapshot takes well under 1 MB. All of the last three days are kept, then one a day
  for a month, then one a week for half a year.
- Files under 4 MB and folders under 2 MB are summed up as *Small files*.
- Sizes are what files really take up on the disk, so files that are only in the cloud
  count as nothing, and Windows' files with several names count once.
- Only built-in drives, no network drives.

## Privacy

Nothing leaves your PC: it never uses the internet. It reads the names, sizes and dates
of files, never what is in them. The snapshots (names of folders and big files) stay in
the plugin's data folder.

## How it works (for developers)

- `space.cs` is one program, compiled on your PC by `space.py` with .NET Framework's
  compiler. It looks at a drive, compares two snapshots, draws the map and says the word
  from the island, and ends after each of these. Nothing of it stays running.
- `main.py` decides when to look, keeps the free space over time, and draws the page.
- `FENN_SPACE_TEST=1` is for tests: windows open outside of the screen, and settings
  pages and emptying the bin are only reported.

## Install

```
git clone https://github.com/lucaslapos8-cloud/fenn-space-tracker "$env:APPDATA\Fenn\plugins\space-tracker"
```

Needs Windows 10 or 11 and Python 3.8 or newer. No admin rights, nothing else is downloaded.

## Changelog

### 1.0.1
- With only drive C: watched, the map no longer offers the other drives.
- Looking at a drive stops at once when you choose another one or close the map. Before, a
  hard disk went on working for minutes.
- Hard disks are read more gently.

### 1.0.0
The first version: the bubble map, the timeline, the free space over time, themes, the
Recycle Bin with real names, and a word from the island when a lot went away.

## License

MIT with an additional notice about deleting files, see [LICENSE](LICENSE). `fenn.py` is
Fenn's plugin helper (MIT, © The Nook contributors). Not made or approved by Microsoft,
Fenn or any app it names.
