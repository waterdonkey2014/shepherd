# Shepherd DMR Probe (vita/dmrprobe, SHPP00008)

**Kit 15 (version 1.1, vita/notes/kit15-fixes.md section 4):** the kit 14.2 probe rebuilt -- (1) the grows with **killMiniApps 0** come first
and the shell is checked with that memory held -- the PS button, the quick menu, **music playing in the Music app**, **a notification the probe
sends**, a screenshot (the owner's 16 Nov rule: only a grant that keeps the Vita's background features may ever reach the play apps); (2)
killMiniApps 1 runs only when the owner presses X at its own question, then the quick menu, the music and a notification once more. The grow is
imported statically, as in 14.2 (DMR's documented form: `sceAppMgrGrowMemory` is a system call of the kernel module SceAppMgr, library
0x8AF17416, NID 0x842FCE8C in vita-headers' 3.60 db -- its 3.63 changes touch kernel libraries only; a run-time lookup through taiHEN cannot find a kernel module's function from an
app). The RESULT answer line gives each kind's grant and shell result apart; the `RESULT dmr` line's `module=` / `unit=` are what a play app's
SHEPHERD_K15_DMR_MODULE / SHEPHERD_K15_DMR_UNIT take.

A small Vita app that asks one question for the port: with the third-party kernel plugin **DMR** ("Download more RAM", by GrapheneCt,
v1.00), can an app at the play apps' memory budget get more main memory, and does the console still work normally afterwards?

- It is built like the play apps: `ATTRIBUTE2=12` in its param.sfo (the ~365 MiB budget), and the memory grow is the first thing it does
  with memory, before anything is sized from the free memory (in the play apps that is the partition that sizes the shared pool).
- DMR lets an app call `sceAppMgrGrowMemory(size, killMiniApps)`. DMR's README caps main memory at 381 MiB, so the most it can add for us
  is about 16 MiB (maybe 0). It adds no video memory.
- **3.65 only.** DMR patches the system at one place that is right on 3.65; the probe reads the real firmware (HENkaku shows a fake one)
  and never calls the grow on any other firmware.
- **The plugin is never in this app or in a kit** (it has no licence). The probe only looks for it: `ur0:tai/config.txt` /
  `ux0:tai/config.txt` read-only, the module name read from `DMR.skprx`, the kernel's module list. Absent = the normal path, no grow call.
- It writes only `ux0:data/shepherd-probes/dmr-probe.txt` (and keeps the previous run as `dmr-probe.txt.prev`). It never writes a config
  file. It sets the clocks to 444/222/222/166 while it runs. It reads (never writes) `ux0:picture/SCREENSHOT/` to count screenshots.

## The two arms (the owner runs each once)

**OFF arm -- before DMR is installed** (the control: the normal path):
1. Install `shepherd_dmrprobe.vpk` (it shows as **Shepherd DMR Probe**). Start a song in the **Music** app and leave it playing.
2. Start the probe. It says "DMR absent: no grow call (the normal path)".
3. When the screen says so, press the **PS button** once; on the home screen, tap the probe to come back.
4. When the screen says so, **hold the PS button** to open the quick menu, close it, then press **X** if it opened (O if it did not).
5. It asks whether the music is still playing: **X** yes, **O** it stopped, **START** no music was playing.
6. It sends a notification: press **X** if it appeared at the top right, **O** if not.
7. When the screen says so, press **PS + START** together for a screenshot, then press **X** if it was taken (O if not).
8. It closes by itself about 15 s later (or press START).

**ON arm -- after DMR is installed** (the owner installs it himself, at that step: `ur0:tai/config.txt` backed up to the Mac first, the
plugin copied to `ur0:tai/DMR.skprx` and named on its own line under `*KERNEL`; then he reboots the Vita -- the kit never carries the plugin and
nothing here writes to the card):
1. Start a song in the Music app, then **Shepherd DMR Probe** again. It says "DMR is running on 3.65: growing main memory now (killMiniApps 0
   ...)" (about 10-30 s).
2. Then steps 3-7 above. The probe keeps the memory it got while you do them.
3. It then asks about killMiniApps 1 (it may close the Vita's background features, the music among them, for now): **X** tries it -- then the
   quick menu, the music and a notification once more -- **O** skips it.

If it freezes or crashes, hold the power button; the log keeps every line written before that.

## Reading the log

The last line is `PASS` (the probe ran; the answer is the `RESULT answer` line) or `FAIL <reason>`. `CASE` lines are written as each step
runs; the `RESULT` lines (what `vita/tools/read-logs.sh` shows) come at the end, the answer first:

| line | meaning |
|---|---|
| `RESULT answer arm=OFF dmr=absent import=static grows_called=0 ... kill0_shell=ok kill1=not_run` | the OFF arm as expected: no grow call, the PS button / quick menu / music / notification / screenshot worked (the control) |
| `RESULT answer arm=ON dmr=running firmware_3.65=yes import=static ... kill0_granted_mib=X kill0_fill=ok kill0_shell=ok kill1=run\|skipped kill1_granted_mib=Y ...` | DMR gave X MiB with killMiniApps 0 (the only kind a play app may use) and the shell worked with it held; Y = what killMiniApps 1 added on top |
| `RESULT shell kill0 ... music=playing notification=seen ...` | each shell check with that kind's memory held |
| `*_fill=BAD` / `*_shell=CHECK` | a granted block read back wrong / a shell check failed or was not answered: read the CASE lines |
| `RESULT memory start_free_mib=... after_grows_free_mib=... held_mib=...` | free main memory and the largest block that can be allocated (1 MiB steps) before and after the grows |
| `RESULT grow kill=0/1 asked_mib=... rc=0x... granted_kib=... largest_mib=a->b fill=ok` | one call: what was asked, the system's return code, what came in (measured), the largest block before -> after |
| `RESULT dmr listed=... file=... module=... loaded=... unit=bytes/MiB/unclear/unknown` | what the plugin check found; which unit the grow's size took, from the measured memory: the first call asks 1 MiB in bytes; if nothing came in (whatever its return code), one call asks "1"; while the unit is unknown, every step that brings nothing in bytes is asked once more in MiB. `unclear` = the 1 MiB ask brought less than half or more than twice that (clamped?); `unknown` = nothing ever came in (then `granted_mib=0` does not tell a unit apart) |
| `CASE ps_button suspended_and_back=yes gap_s=...` | the probe saw itself suspended and resumed (RTC minus process time) |

## Build (Mac)
`./build.sh` (needs `~/vitasdk`, cmake, ninja; the build dir is `DMRPROBE_WORK`, default `$SHEPHERD_WORK/dmrprobe`). Writes
`out/shepherd_dmrprobe.vpk` and `out/build.txt` (the VPK's SHA-256). `plugincheck/` is a copy of the probes repo's `libs/plugincheck`
(commit 666fc0f, unchanged; our own code).
