# What your FlashProof result means

FlashProof ends every test with a result in plain words and a next step. This page explains each result: what it means, and what to do. The quoted lines are exactly what the app shows. Where the app fills in a number, this page writes *X* or *Y*.

## In short

| Result | In short | What to do |
|---|---|---|
| [Passed: capacity confirmed](#passed-capacity-confirmed) | Every byte tested was stored correctly, and the size is real | Use it, and keep backups |
| [Passed: capacity not checked](#passed-capacity-not-checked) | The tested part works, but your files left too little room to check the size | Empty the drive and test again if you want the size checked |
| [Fake capacity](#fake-capacity) | The drive is smaller than it claims | Use your backup, or copy off what you can, then return it |
| [Not storing data](#not-storing-data) | The drive doesn't keep what's written to it | Copy off what you can and stop using it |
| [Data errors](#data-errors) | The drive loses or mixes up data | Copy off what you can and stop using it |
| [Connection problem suspected](#connection-problem-suspected) | The test lost contact with the drive, or Windows had to retry reads or writes | Try another port or card reader, then test again |
| [Interrupted](#interrupted) | The test didn't finish | Test again |

Before a test, each drive also has a status: see [Before testing](#before-testing-the-drives-status). Inspect has results of its own: see [Inspect](#inspect).

## Full test results

The Full test fills the drive's free space with test data, reads all of it back, and checks every byte. Your existing files are kept. It always gives two answers:

- **Storage:** does the space that was tested work?
- **Capacity:** is the drive's size real? This needs about 95% of the drive to be tested, so it's checked only on a drive that's empty or nearly empty.

### Passed: capacity confirmed

> The drive worked correctly today and its full capacity is real. Keep backups.

**What it means.** FlashProof tested at least 95% of the drive. Everything it wrote came back exactly right, with no errors. The drive stores data correctly, and its size is real.

**What it doesn't mean.** It doesn't tell you how long the drive will last. Flash drives and memory cards can fail without warning, whatever a test said before.

**What to do.** Use it. Keep a copy of anything important somewhere else.

### Passed: capacity not checked

> The *X* GB tested worked correctly today. Only *Y*% of the drive was tested, so its real capacity wasn't checked. To check it, copy your files off, delete them, and test again.

**What it means.** The space that was tested works. But your files take up part of the drive, and FlashProof never writes over them, so less than 95% of the drive was tested. A fake drive can store its first gigabytes correctly and fail only beyond its real size, so the size can't be confirmed from part of it. FlashProof also checks that the test didn't change your files, but it looks at samples of them, not at every byte, so keep your backup until the drive has passed while empty.

**What to do.** If you want the size checked:
1. Copy your files from the drive to your computer.
2. Delete them from the drive.
3. Run the Full test again.
4. Copy your files back.

### Fake capacity

> Only about *X* GB of the claimed *Y* GB actually stores data. Files on it may be damaged or missing, so use your backup, and don't replace it with copies from this drive. No backup? Copy off what you need and check that the copies open. Then return it if you can. Don't trust a smaller partition as a fix.

**What it means.** The drive tells Windows it's bigger than the memory inside it. Data written beyond the real size is lost, or overwrites data written earlier. This is what fake drives and cards do.

**What to do.**
- **Return it** to the seller if you can. "Copy report" or "Save report…" gives you a text report of what the test found, to show the seller.
- **Check the files that were already on it.** On a fake drive, writing to the free space can overwrite them. Use your backup, and don't replace it with copies from this drive: a damaged file can still have the same name, size and date.
- **Don't fix it with a smaller partition.** The drive still reports the false size, so formatting it again later, or using it in a camera or another device that trusts that size, can lose your data again.

### Not storing data

> This drive isn't saving what's written to it. Copy off anything important and stop using it.

**What it means.** From the start of the test, what FlashProof wrote read back as empty, or as old data that was there before. The drive accepts writes but doesn't keep them. Failing drives and some fakes do this.

**What to do.** Copy off anything important that still reads correctly, then stop using the drive.

### Data errors

> This drive is losing or mixing up data. Copy off anything important and stop using it.

**What it means.** Some of the data read back wrong: changed bits, garbage, data in the wrong place, parts that couldn't be read at all, file-system errors while writing, or changes in files that were already on the drive. Any of these means the drive can't be trusted with your files.

Sometimes the app says first what happened:

> While writing, the drive damaged its own file system: its partition table or volume ID changed, though it stayed plugged in. Fake and failing drives do this.

That means the drive overwrote its own beginning during the test, where Windows keeps the information about the drive's partitions. Windows may then show the drive as empty or ask to format it. If you need files from it, don't format it: try a file-recovery program or service first.

> A file that was already on the drive couldn't be read, so the test stopped before writing anything.

Before it writes, FlashProof reads small pieces of the files on the drive. If the drive can't read one of them, it may already be losing data, and hours of writing could make that worse. Copy off what still opens. Try the rest with another port or card reader: that can be the cause too. If you still need files that don't open, use a file-recovery program or service before you test this drive again.

> Files that were already on the drive changed while the test was writing. Fake drives do this: new data overwrites older files. Some of your files on it may now be damaged, so use your backup, and don't replace it with copies from this drive.

A fake drive that is nearly full can store all of the test's data correctly, but only by overwriting your files with it. FlashProof reads small pieces of the files on the drive before and after the test to check that they didn't change, and keeps no copy of them. If the app says this, many of your files may be damaged, so use your backup.

**What to do.**
- Copy off anything important that still reads correctly, then stop using the drive.
- If you used a card reader or a USB hub, testing once more with another reader or port can show whether the problem follows the drive.

### Connection problem suspected

> Try another USB port or card reader, then test again.

The app first says what happened, usually one of these:

> Windows lost contact with the drive while writing, though it stayed plugged in. This can be the USB port, a hub or cable, or the drive itself.

> The drive disappeared from Windows while writing, though it wasn't unplugged. This can be the USB port, a hub or cable, or the drive itself.

(Instead of "while writing" it can say "while reading back" or "during the test".)

If the drive never lost contact, but Windows' log shows that some reads or writes worked only after another try, the app says:

> Everything read back correctly, but Windows had to retry *N* reads or writes during the test. This can be the USB port, a hub or cable, or the drive itself.

**What it means.** The test lost contact with the drive, or Windows had to retry reads or writes. That can be the USB port, a hub or extension cable, the card reader, or the drive itself. If the test lost contact, this result says nothing about whether the drive stores data correctly. If it needed retries, the data was right this time, but something is unreliable.

**What to do.**
- Plug the drive straight into a port on the computer, not through a hub or extension cable. For a memory card, try another card reader if you have one.
- Run the Full test again.
- If it happens again on another port or reader, the drive itself is the likely cause.

**"Did you unplug it?"** If the drive disappears during a test, FlashProof asks:

> The drive disappeared during the test. Did you unplug it?

If you answer yes, the result is [Interrupted](#interrupted). If you answer no, it's Connection problem suspected. FlashProof doesn't ask when the drive never left Windows' list of drives, or when it had already found wrong data.

### Interrupted

> No result. Don't rely on this run.

The app then gives the reason:

- "The test was stopped."
- "The drive or card changed during the test."
- "The drive was removed during the test."
- "The PC went to sleep during the test."
- "FlashProof was closed during the test."
- "FlashProof couldn't save the test's record on this PC. Another program may be using it, or the PC's disk may be full."
- "The test stopped unexpectedly."

**What it means.** The test didn't finish, so there's no result: not good, not bad.

**What to do.** Run the Full test again when the drive can stay plugged in until the end. FlashProof keeps the PC awake during a test, but closing a laptop's lid can still put it to sleep.

**Test files.** If the test stopped before it could clean up, its files stay on the drive, and the app says so:

> The test files are still on the drive, in the folder FlashProof-*session*. Delete them before you test again: FlashProof's list of drives has a button for it.

If FlashProof can't tell, for example because the drive had stopped responding and the test had to be ended, the app says:

> Test files may still be on the drive, in the folder FlashProof-*session*. If they are, FlashProof's list of drives has a button that deletes them.

### Unplug and replug before verifying

This is an optional box on the screen before the Full test:

> Stronger proof: some fake drives keep the newest data in a small memory that empties when they're unplugged. When writing ends, FlashProof asks you to unplug the drive and plug it back in, so stay near the PC.

When writing is done, click "Eject now", unplug the drive, wait 5 seconds, and plug it back in. FlashProof notices by itself when it's back, checks that it's the same drive, and then reads everything back. If you plug in a different drive, FlashProof won't touch it. For a memory card, unplug the whole reader and plug it back into the same port.

If the drive comes back without the test's files, the app says:

> The drive that was plugged in doesn't have this test's files, or they can't be read. Plug in *the drive*, or press Stop. If this is the drive you tested, it may not have kept the data: press Stop, then run the Full test again without unplugging.

Run without unplugging, a drive that can't keep data gets [Not storing data](#not-storing-data).

## Before testing: the drive's status

The first screen lists your USB drives and memory cards, each with a status. The computer's internal SSDs and hard drives aren't listed.

### Ready to test

Inspect and the Full test can both run.

### No card

> Insert or reseat the card.

The card reader is there, but Windows sees no card in it. Take the card out, put it back, then try another reader. If no reader sees it, the card itself has probably failed; a data-recovery service may still get files off it. A USB stick with this status has probably failed too.

### Not working

> Windows sees something plugged in, but it isn't working. Try another port. If it still fails, it's probably dead. Unplug it: a drive in this state can stop some PCs from starting up.

Windows found a USB device but couldn't start it (the app may add "Windows reports problem code *N*."), or found USB storage that never showed up as a drive.

If the device was turned off in Device Manager, the app says this instead:

> It's turned off in Windows. Turn it on in Device Manager, then press Refresh.

### Ejected

> Windows has ejected it. Unplug it, or plug it back in to use it.

The drive was ejected ("Safely remove"), but it's still plugged in. This isn't a fault in the drive.

### Write protected

> Check the lock switch on SD cards and adapters. If it's unlocked and still protected, the card has probably locked itself after failing. Copy off your files.

The drive or card refuses to be written to. Full-size SD cards and microSD adapters have a small lock switch on the side: slide it away from "Lock" and try again. If it's unlocked and still refuses, you can probably still read your files, so copy them off.

### Writing blocked by Windows

> Windows on this PC is set to block writing to removable drives. This isn't a fault in the drive.

A setting on this computer stops all writing to removable drives. On a work or school computer, the IT department usually sets this. Inspect still works. To run the Full test, use another computer, or ask whoever manages this one.

### Not supported

The drive isn't the kind FlashProof tests. The app says which:

- "External SSDs and hard drives aren't supported in this version."
- "Built-in storage (eMMC) isn't supported."
- "This kind of device isn't supported."

A few genuine USB flash drives describe themselves to Windows as fixed disks, like an external hard drive. FlashProof can't tell them apart, so it doesn't test them either.

### Can't test

The drive is the right kind, but something stops a test right now. The app says what, and what to do:

- "Less than 268 MB is free. Copy some files off to make room, then test again." If an earlier test's files are on the drive, the app names those instead: see [Files from an earlier test](#files-from-an-earlier-test).
- "A partition on it is bigger than the drive itself: a sign of a fake drive or a damaged format. Copy off anything important."
- "It isn't formatted as FAT32, exFAT or NTFS, or Windows can't read its format. If it opens in File Explorer and holds files you need, copy them off first. If it doesn't open, don't format it: try a file-recovery program or service first. If you don't need the files, format it in Windows (this erases it), then test it."
- "Windows couldn't read this drive just now. Unplug it, plug it back in, then press Refresh. If it still says this and you need the files on it, don't format it: try a file-recovery program or service first."
- "It's encrypted with BitLocker and locked. Unlock it in File Explorer, then test again."
- "It holds files that Windows or FlashProof needs while running, so FlashProof won't write to it." If you started FlashProof from this drive, copy it to your computer and start it there.
- "Its volume spans more than one disk, which FlashProof can't test."

One reason can also end a Full test that had already started:

- "Windows or another program on this PC stopped FlashProof from using the drive. That doesn't mean the drive is faulty. Close other programs that use it, or try another PC, then test again."

A program that has the drive's files open can cause this, and so can security software that blocks USB drives, as on many work PCs.

### Files from an earlier test

When a test stops or finds a problem, its files stay on the drive. The app then says so next to the drive's status, and before the next Full test:

> An earlier test left its files on this drive, in the folder *name*. "Delete test files" in the list of drives removes them and frees their space.

> Earlier tests left their files on this drive, in *N* folders whose names start with FlashProof-. "Delete test files" in the list of drives removes them and frees their space.

**Delete test files** asks first. It deletes only the files that FlashProof's own record of that test lists, and then their empty folder.

The record is on the computer that ran the test. On another computer, or if the record was deleted, there's no such button, and the app says how to delete the files yourself:

> An earlier test left its files on this drive, in the folder *name*. Delete that folder to free its space, then press Refresh in the list of drives.

> Earlier tests left their files on this drive, in *N* folders whose names start with FlashProof-. Delete those folders to free their space, then press Refresh in the list of drives.

FlashProof puts only test data in these folders, never your files. While they're there, the next test can't use their space, so it may not be able to check the drive's size.

## Inspect

Inspect only reads from the drive. In seconds, it reads the size the drive claims and its partitions, whether it accepts writes, and Windows' log of disk errors from the last 24 hours. It can also read every file on the drive.

### No problems found

> No problems found in these checks.

> This isn't a health pass: a fake or failing drive can pass these checks. Only the Full test checks that data is stored correctly.

Inspect looks at what Windows can report without writing anything, and a fake drive reports what it wants. Use the Full test to know whether the drive can be trusted.

### Problems Inspect can find

- "The drive refuses writes." See [Write protected](#write-protected).
- "A partition is bigger than the drive itself: a sign of a fake drive or a damaged format." Copy off anything important, then run the Full test if the drive can be tested.
- "Windows logged disk errors for this drive in the last 24 hours." The drive, its connection or the reader had trouble recently. Copy off the files you need first. Then try the Full test, preferably on another port.
- "Windows logged disk errors in the last 24 hours that may be from this drive." Windows can't say for sure that the errors were this drive's: each one's note below says why.
- "Some files couldn't be read." The list shows which, with Windows' error code.
- "The drive disappeared while its files were being read. Plug it back in, go back to your drives, and try again." The drive was unplugged, or the port, a hub or cable, the reader or the drive itself lost contact. The files that weren't read yet aren't counted as unreadable.

If Inspect finds any of these and the drive can be tested, it also says:

> If you need the files on this drive, copy them off first. Don't run the Full test before that: it writes to the drive, which can make things worse.

### Disk errors

The disk errors it finds are listed with their time:

- **Bad block:** part of the drive couldn't be read or written.
- **Controller error:** the drive, or its connection, didn't answer Windows properly.
- **A read or write had to be retried:** Windows had to try again, so something was unreliable. The log doesn't say whether the second try worked.
- **A read or write failed:** Windows couldn't read or write something on the drive. It may have lost its connection for a moment. Pulling a drive out while Windows is still writing to it can cause this too.
- **The drive stopped responding and was reset.**
- **Unplugged without ejecting first (not an error):** shown, but never counted.

Some lines carry a note:
- "Not counted: Windows logs these itself when a drive is ejected during a FlashProof test, while it checks whether the drive is still ready."
- "Logged before this drive was last plugged in, under the same disk number, so it may have been another drive."
- "The driver that logged this can't say which drive it was, so it may have been another one."

### Read every file

> Reads every file to check that it can be read. A file that reads fine may still hold wrong data.

A file that can't be read may be damaged, but the port or card reader can also be the cause: try another one before you give up on the file. A file that reads fine may still have changed, since FlashProof can't know what your files should contain. Files that Windows or another program blocks (in use, or access denied) are skipped and counted separately.

If your files take up more than about 5% of the drive and Inspect found no problems with it, Inspect also says:

> This drive holds files. Copy them off before the Full test: writing to a fake drive can damage them, and only an empty drive gets its capacity checked.

With fewer files it doesn't say this. Copy them off all the same.

## Other things on the result screen

**Sizes.**

> Drives are sold in GB (a billion bytes). Windows counts in GiB (1,073,741,824 bytes), so a 64 GB drive shows as about 59.6 GiB.

This is why a genuine drive looks smaller in Windows than on its packaging. It isn't a sign of a fake.

**Speed.** FlashProof shows the average and the worst sustained speed for writing and for reading back, and a chart over the whole test. Its wording is "worst sustained write on this PC", because the speed depends on the port, any card reader and the computer, not only on the drive. Some drives write fast at first and slow down as they fill; the chart shows that. If reads were 40 MB/s or slower, the app adds:

> Reads were 40 MB/s or slower: they may be limited by a USB 2.0 port or card reader.

FlashProof doesn't certify speed classes (the speed ratings printed on cards).

**Tested.** How much of the drive was tested, and how much wasn't: the part used by the file system and your existing files is never written.

**The report.** "Copy report" and "Save report…" give a plain-text report you can paste or send. Serial numbers are hidden unless you tick "Include serial numbers". Its "Records" line counts the 512-byte pieces of test data that were checked:

- **OK:** came back exactly as written.
- **Bit errors:** a few bits changed. The memory is wearing out.
- **Misplaced:** data written to one place came back from another. A fake drive wraps around like this; a failing one can too.
- **Stale:** data from an earlier test came back. The write never happened.
- **Blank:** came back empty. The write was dropped, or there's no real memory there.
- **Garbage:** came back as something else entirely.

## What FlashProof never tells you

- **A health score or "remaining life".** A test shows how the drive behaved today. Most flash drives and cards don't report their wear, so no test can say when one will fail.
- **That a drive is "genuine".** A pass means the space that was tested stored data correctly. Only "Passed: capacity confirmed" also means the size is real. Neither says who made the drive.
- **Anything about drives it didn't test.** Results are about this drive, on this computer, today.
