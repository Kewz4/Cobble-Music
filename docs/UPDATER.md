# Kewz's Cobblemon updater

`CobbleMusicUpdater.exe` is a self-contained Windows executable that Prism
Launcher runs before Minecraft. It keeps a friend’s approved Kewz's Cobblemon
files current without touching player data.

## Runtime behavior

On each Prism launch, the updater:

1. selects the highest-version stable GitHub Release tagged `modpack-v*` that
   contains the required manifest assets;
2. downloads the small manifest and detached Ed25519 signature with strict
   response-size limits;
3. verifies the raw manifest with the public key compiled into the EXE before
   reading any remote paths, hashes, or URLs;
4. downloads the signed payload in resumable chunks, verifies every chunk and
   the reconstructed ZIP with SHA-256, then validates every extracted file;
5. applies a journaled, rollback-capable transaction under an instance lock;
   and
6. repairs missing managed files on later launches by checking their recorded
   size before declaring the installed version healthy.

Only these areas of the instance’s `minecraft` directory are ever eligible:

- `mods/`
- `resourcepacks/`
- `shaderpacks/`
- `config/`
- `defaultconfigs/`
- `kubejs/`
- `scripts/`

The compiled allowlist cannot be widened by `updater.json`. Saves, logs,
screenshots, servers, accounts, and arbitrary remote paths are never managed.
The updater refuses junctions/symlinks in target paths.

Updater 1.2.6 adds a separate signed `seedFiles` inventory for reviewed
first-install defaults. A seed may be `options.txt`, a reviewed `config/`
file, or a top-level Axiom JAR. Seeds are copied only into a pristine install;
they are never written into installed updater state, size-checked, repaired,
deleted, or reapplied. Existing settings and existing absence both win. This
lets a new client start with the canonical keybinds, video settings, music UI,
Atmospherics selection, and particle/performance configuration while every
player remains free to change or remove them afterward. Axiom is likewise an
optional player-owned mod: removing, disabling, or replacing any Axiom JAR
does not trigger pack validation or a payload download.

Updater 1.2.7 adds a signed stable updater channel. The friend-facing Prism
command remains checksum-pinned to one immutable bootstrap generation. That
bootstrap retains a separately named, checksum-pinned 1.2.7 verifier and uses
the compiled Ed25519 release key to authenticate the current updater version,
release tag, byte length, and SHA-256 before atomically replacing the runnable
EXE. The unsigned branch pointer and GitHub asset URL provide availability,
not trust. A cached signed descriptor supports offline launch, and a replayed
older descriptor cannot downgrade an already trusted updater.

Updater 1.2.8 adds managed shaderpack delivery and a persistent one-time seed
ledger. New reviewed defaults can now be offered to an existing installation
once: an existing file always wins, a newly missing default is initialized once,
and a later edit or deletion remains player-owned. When upgrading state written
by 1.2.6/1.2.7, the signed base manifest marks its older seeds as already
offered, so the migration cannot reinstall a removed Axiom JAR or resurrect an
intentionally deleted old setting. The updater also recognizes the exact full
state of a current `.mrpack`, including a schema-v2 release, and can adopt it
without downloading an older multi-gigabyte baseline.

Updater 1.2.9 adds narrowly scoped corrective seed offers. A signed schema-v2
manifest may list selected declared `seedFiles` again in `reofferSeedPaths`.
During that release only, a listed file is initialized if and only if it is
missing; an existing player file is never compared or overwritten. This repairs
a packaging mistake that previously recorded a default as offered without
turning mutable settings into managed content or resurrecting unrelated removed
defaults. Exact-baseline adoption is disabled while any corrective target is
missing so adoption cannot silently skip the repair.

Updater 1.2.10 adds exact corrective reconciliation for installs that an older
updater already marked current while leaving known legacy files behind. Signed
cleanup may accept multiple reviewed size/SHA-256 identities for one path, so
official old Packed Packs profiles and unpacked shader generations can be
replaced while any modified player copy is preserved. It also supports a
signed managed-to-seed transition in a delta when the old signed base identity
is listed for exact cleanup and the target seed is re-offered. Top-level Iris
shader option sidecars are therefore player-owned after migration. A separate
text migration is compile-time restricted to the exact `shaderPack=` line in
`config/iris.properties`; it cannot rewrite `options.txt`, keybinds, video,
sound, Sodium, Voxy, or arbitrary mod settings. Corrective reconciliation runs
even when local state already names the target release, and committed seed
refreshes remain recoverable across an interrupted launch.

Updater 1.2.11 adds one deliberately narrow, ledgered exception for the legacy
Contest Tracker `K` collision. A signed manifest may contain only the complete
reviewed pair that unbinds Iris shader toggle and Fancy Toasts while Contest
Tracker is still exactly bound to `K`. The updater inspects that migration once
and commits its stable ID with the surrounding file transaction even when the
player's layout is already custom, missing, duplicated, or otherwise ineligible.
Afterward, `options.txt` is never reconsidered: later keybinds, video, sound,
Sodium, and Voxy choices cannot trigger a repair or be undone. `options.txt`
may not be re-offered in the same release, so an existing player-owned absence
also remains respected.

Updater 1.2.19 fixes fresh-install sourcing. Convergence builds two plans and
downloads the cheaper: per-file cheapest payload, or newest schema-v1 baseline
first. The baseline plan used to take a file the newest baseline lacks from the
newest *older baseline* holding its exact bytes; when 1.0.57 rolled
InventoryParticles back to 3.0.0 (bytes last in the 1.0.6 baseline), every
fresh install downloaded 1.0.55 plus all 4.47 GiB of 1.0.6 (9.40 GiB) for one
1.7 MiB jar. Such a file was re-shipped after the baseline, so it now comes
from the newest release holding its bytes: a fresh 1.0.57 install is 1.0.55 +
1.0.56 + 1.0.57 (4.93 GiB). The chosen plan is written to `updater.log`
(`Sourcing plan: ...`). `CobbleMusicUpdater.Tests --sourcing-regression <dir>`
replays a fresh install against every signed manifest in `<dir>`.

Updater 1.2.20 fixes a launch block introduced with the 1.2.17 runtime-config tolerance: convergence
tolerated a game-rewritten `config/gravels-extended-battles.toml` / `.rpo`, but the pre-commit check still
demanded their signed bytes, so every update after the game had rewritten them rolled back with "Adopted
managed file changed before commit" and exited 3. The commit check now tolerates them exactly as it tolerates
the official Packed Packs profiles.

Updater 1.2.21 closes a gap in convergence: it replayed only the target release's `deletedFiles`, so a player
who skipped a release (for example because that update rolled back) kept whatever that release removed, even
after their recorded version caught up (BetterF3 stayed installed after 1.0.58 removed it). Convergence now
removes any file that some published release deleted or listed in `legacyCleanup` and that the target no
longer ships, but only while it is still byte-identical to the official copy, and it does so even when the
recorded version already matches. 1.2.21 also accepts one more reviewed one-time `options.txt` migration,
`options-ftb-force-complete-c-v1`: FTB Quests 2101.1.36 put "Force-complete Hovered" on C, the key Cobblemon's
Summary uses; exactly that default line becomes unbound, and a manifest carrying it requires updater 1.2.21.

Updater 1.2.22 adds **lite mode** for weak PCs (Kewz, 2026-09-23: a Ryzen 7 2700 + RTX 3050 should run the pack
well with shaders). Everything a lite PC changes is listed in the signed manifest's `performanceProfiles.lite`, so
the lists change per release without an updater release. Lite never changes shaderpack options, Iris settings or the
shader profiles; the updater refuses such targets. The invariants:

- **Decision.** `minecraft/cobble-music-updater/performance-mode.txt` holds `mode=auto|lite|full` and is honoured
  every launch (the updater creates it with `mode=auto` and only ever refreshes its `# This computer:` status line,
  which states the processor, the best graphics card, their scores and the lines in plain words). With `auto` nothing
  is measured (round 2, Kewz 2026-09-24: "build an entire list of cpus/gpus with score"; the round-1 benchmark mostly
  timed memory latency): the updater looks the hardware up in its embedded tables `HardwareDb/cpu_scores.json`
  (PassMark single-thread rating, 4382 processors) and `HardwareDb/gpu_scores.json` (PassMark G3D Mark, 2769 cards,
  plus 319 NVIDIA laptop device ids), built by `workspace/shared/lite0924/hwdb`. Names go through ONE normaliser,
  `hwdb-norm-1` (`HardwareDb.cs`, a step-for-step port of `hwdb_norm.py`, pinned by the 246 hwdb test vectors), then
  an exact lookup with no fuzzy fallback. The processor is `HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0`
  `ProcessorNameString`; adapters come from the display-class key (`DriverDesc`, `MatchingDeviceId`,
  `HardwareInformation.qwMemorySize`; no WMI, which caps memory at 4 GiB). Only REAL adapters count: present
  (SetupAPI `DIGCF_PRESENT`, matched by driver key, so leftovers of removed cards drop out), a PCI hardware id of
  vendor 10DE, 1002, 1022 or 8086 (`MatchingDeviceId`, or the present device's hardware id), and not a Basic Display,
  remote, virtual, indirect or USB adapter. The PC is lite when the processor score is below
  `detection.cpuSingleThreadBelow` **or** the best real adapter's score is below `detection.gpuScoreBelow`. Hardware
  missing from the tables does not vote (a real adapter that is not in the table stops the graphics vote, because it
  could be the best card); nothing known = full. The verdict and its inputs are kept per Windows user in
  `%LOCALAPPDATA%\CobbleMusicUpdater\performance-detection.json` (schema 2) and re-decided only when the hardware
  fingerprint (processor name + real adapters), the table version (`hwdb-norm-1/<fetched>/<sha>`) or the signed lines
  change; a launch whose registry reads fail keeps the stored verdict and saves nothing. One log line states every
  name, the table key it matched, the score and rule, the ignored adapters and why, the lines and the verdict.
  `CobbleMusicUpdater.Tests --probe-hardware [<cpu line> <gpu line>]` prints exactly that for the PC it runs on.
- **Mods** listed in `disabledMods` (exact managed top-level jars) are renamed to `<jar>.disabled`, the Prism
  convention Fabric Loader ignores. Convergence counts an exact `.disabled` copy as installed (lite-listed mod while
  lite, or one this instance's ledger says lite switched off), so it is never downloaded again, and full renames it
  back byte-exact. A player's own `.disabled` copies are never deleted; a mod the player turns back on by hand stays
  on. A release that updates a lite mod delivers the new jar and lite switches it off again; a release that retires
  one also removes lite's disabled copy. Before switching anything off, the updater reads `fabric.mod.json` of every
  enabled `mods/*.jar` and of the listed jars, nested jars included (`LiteModGuard`, once per release and list, the
  result kept as `modCheck` in the lite record). The whole mod list is refused - no mod is switched off, packs and
  settings still apply - when a listed jar is a critical mod (fabricloader, fabric-api, cobblemon, sodium, iris,
  packed_packs, the Subtle Effects join fix `kewz_subtle_stub`, ...) or carries Mod Menu's `library` badge, or when an
  enabled mod (top-level or nested) has a `depends` entry that only the listed jars provide (`recommends`/`suggests`
  only warn in Fabric Loader and are not counted). The join fix `mods/kewz-subtle-effects-stub*.jar` can never be
  listed at all: a signed profile naming it is rejected like any invalid manifest.
- **Resource packs** in `removedPackIds` are taken out of the two official Packed Packs profiles once per signed
  profile revision (the profile's own formatting is kept). Full writes back the saved original bytes, or re-inserts
  the ids at their old positions when Packed Packs re-serialized the file. When the file is back to the exact signed
  bytes (the player deleted it and convergence restored it), lite filters it again; a profile Packed Packs rewrote with
  other bytes is the player's choice and is left alone.
- **Settings** in `settings` are edited once, one value each, only in a compiled allow-list of player-owned files
  (`options.txt` key:value; Sodium, Sodium Extra, Voxy, voxy-server-side, AS-Outline, AsyncParticles and Gnetum JSON
  by dotted key path to a scalar; Xaero world map / minimap `cobbleverse.cfg` key = value). The key must occur exactly
  once; the previous value is recorded; every other byte (order, spacing, comments, CRLF, BOM) is kept. A value the
  player changes afterwards is never overwritten, and full puts back the recorded value only while the lite value is
  still there. A missing file or key is skipped (retried on later launches), never created.
- **Transactions.** Each switch is one journaled transaction after normal convergence, recorded in
  `minecraft/cobble-music-updater/performance-state.json` (journal field `performanceOutcomes`). A failure rolls it
  back and is logged; Minecraft still starts with the pack as it was. A release without a lite list, or `mode=full`,
  undoes everything in the ledger. FULL PCs with an empty ledger are not touched at all.
- **Compatibility.** A manifest with `performanceProfiles` must require updater 1.2.22 (parser and publisher).
  Proven with the unchanged 1.2.21 source: it ignores the unknown section when the floor is 1.2.21 (full pack) and
  rejects the release ("requires updater 1.2.22") when the floor is 1.2.22, so the stable channel must serve 1.2.22
  before such a release is published (the publisher refuses otherwise).

Updater 1.2.27 lays **true Vulkan in low performance mode too** (Kewz, 2026-12-25: "my friend has a 3050 and true vulkan isnt
avaiable he is on latets drivers too"). Until 1.2.26 light mode won: every RTX 3050 is below its line, so nobody with one was ever
offered true Vulkan. Now both go together, in the full pack and in light mode alike: the offer in `capabilities.json`, the default
for whoever never chose (5,500 MB of card memory, as before), the choice, the way back. The mods of the two lists are different
jars; light mode is laid first and true Vulkan after it, each in its own transaction. Should a release name one jar in both lists,
the copy light mode has switched off counts. `CobbleMusicUpdater.Tests.exe --check-light-true-vulkan <manifest.json> <mods folder>
<folder with the set's jars>` runs the light-mode guard over the real jars of both.

Updater 1.2.26 **asks before low performance mode** (Kewz, 2026-12-25: "add a button, that says in the intaller, we have
detected that modpack will run better on low perfomance mode for you, would you like to enable it or try with full first?"):
when `performance-mode.txt` says `mode=auto` and the check says lite, a window in front of the card asks once, before anything
is downloaded, with two buttons (Spanish on a Spanish Windows). The answer becomes the mode line, `mode=lite` or `mode=full`,
so nobody is asked twice; whoever had low performance mode by itself is asked at the next start. Without a window (`--no-ui`),
or without an answer (closed, five minutes), everything is as before: low performance mode for this start, nothing written,
asked again next time. Code: `PerformanceQuestion.cs`, `PerformanceQuestionForm.cs`; tests: `--performance-question`; pictures
of the real window: `CobbleMusicUpdater.Tests.exe --question-pictures <folder>`.

Updater 1.2.25 makes **true Vulkan the default** (Kewz, 2026-12-25: "I said true Vulkan default. From start for everyone."): a
player without `config/kewz-renderer.json` gets it at the very first start, when the release offers the set, light mode is off,
no earlier try went back, the Ultimate look (OpenGL only) is not on, and the best real graphics card (NVIDIA, AMD or Intel, present
in the PC) has 5,500 MB or more. The updater then writes `{"renderer":"true_vulkan","by":"default"}`, the same line the game
writes; `by` says that nobody chose it by hand. Any file there is a choice and is never changed by the default. A card that cannot
do it goes back to the normal version by itself, as before. `--check` writes nothing.

Updater 1.2.24 adds **true Vulkan** (Kewz, 2026-12-23: "I asked for true Vulkan on launch."): before the game starts it
lays one of two sets of mods, `standard` or `true_vulkan`. The second set is the same release with some jars taken out
and some put in; both lists stand in the signed manifest and change per release without an updater release:

```json
"rendererSets": { "true_vulkan": {
    "remove": [ { "path": "mods/<jar of this release>.jar", "size": 1, "sha256": "..." } ],
    "add":    [ { "path": "mods/<jar put in instead>.jar", "size": 1, "sha256": "..." } ] } }
```

- **Choice.** The game writes `config/kewz-renderer.json`: `{"renderer": "true_vulkan"}` or `{"renderer": "standard"}`. The
  updater reads it before each start; missing, unreadable or any other word means standard. The file is never part of a
  release or an `.mrpack` (it would switch every player). Light mode wins over true Vulkan.
- **Offer.** `cobble-music-updater/capabilities.json` holds `rendererSets` (`["true_vulkan"]` when the installed release
  carries the set and light mode is off, else `[]`), `active` (what lies in `mods/` for this start) and `lastResult`
  (`null`, or `what` and `at`; `what` is `laid`, `returned`, `went_back` or `failed`). The game shows its button only when
  the file names the set. A release that never had a set writes no such file.
- **Files.** The jars of `add` travel in every payload that carries the set, under `z-renderer-sets/true_vulkan/mods/`, so
  no updater lays them as part of the pack. Jars that are not in `mods/` lie in `cobble-music-updater/renderer-store/`,
  named by their SHA-256. A set comes from that store, else from a payload this PC still has, else by downloading only the
  payload parts that hold it (the zip is read through its parts; the root sorts last, beside the zip's index).
- **Moves.** One journaled transaction each way, on the lite-mode machinery; `renderer-state.json` records what was moved
  and is written inside it. Everything both directions need is checked in the store before the first jar leaves `mods/`.
  While true Vulkan is laid, convergence does not miss the jars that were taken out, repairs nothing of the set as a
  leftover, and still quarantines a second copy of any mod id of either side; the last step repairs the set itself. When
  the lists change, the standard set comes back first, the release is installed as always, and the new lists are laid. A
  lost or damaged record counts as standard: convergence takes the standard jars back out of the store and removes exact
  copies of the set's jars, so the two sets never mix.
- **Way back.** The very last step before a start with true Vulkan writes `true-vulkan-trying.json` (`at`, `attempt`,
  `release`); our mod in the set deletes it at the title screen. Still there at the next start: with a crash report or an
  `hs_err_pid*.log` younger than the note the updater goes back at once; without one the game may have been closed while it
  loaded, so it gets one more try and the updater goes back after that. Going back lays the standard set, sets the choice to
  standard, deletes the note, records `went_back` and says "True Vulkan did not start last time, so the normal version is
  back." It happens before the release check, from the store, so it also works without internet. The note is written after
  the memory-settings step, so a start that step cancels is not counted.
- **Errors.** Anything that goes wrong while the set is laid or repaired is undone, ends with the standard set and a start,
  is recorded as `failed` and tried again next time.
- **Unsound lists.** The publisher refuses them. Should one get into a release anyway, the updater drops the whole set, says
  so in `updater.log` and installs the release with its standard set: an extra never keeps anybody from playing.
- **Compatibility.** The section asks for **no** newer updater. 1.2.22 and 1.2.23 skip it and lay the standard set (proven
  with their unchanged sources), and the Linux updater reports itself as 1.2.22, so a floor above 1.2.22 would lock it out.
  `$PinnedUpdaterVersion` in `tools/CobbleMusicRelease.Core.psm1` keeps that ceiling.
- **Checks.** `CobbleMusicUpdater.Tests --renderer-sets` runs only these tests. `CobbleMusicUpdater.Tests --renderer-e2e
  <new folder> [<staged release> <staged release>]` plays ten whole starts of a made-up instance.

Network trouble, GitHub rate limiting, a missing release, or invalid remote
content leaves the last known-good local pack unchanged and lets Prism launch.
A run that ends **Blocked** (local recovery needs attention, an integrity or
apply failure, an unfinished install another process still holds, or
`allowOfflineLaunch: false` without GitHub) fails the launch. The pinned
friend bootstrap ignores the updater's exit code, so since 1.2.18 the updater
itself ends its verified pre-launch `powershell.exe` (parent chain
powershell -> prismlauncher, checked with creation-time guards) with exit code
3; Prism then fails the pre-launch step and does not start Minecraft. Under the
legacy direct command the updater's own exit code 1 does the same.

### One updater per instance (lock v2, 1.2.18)

`update.lock` keeps the 1.2.17 file and `FileShare.None`, so old and new
builds still exclude each other. Only a sharing violation counts as busy
(10 attempts, 250 ms apart); other I/O errors are real errors. The holder
writes `update.lock.owner.json` (pid, start time, exe, Prism chain, phase,
2 s heartbeat, progress) and listens on
`Local\CobbleMusicUpdater.Stop.<identity hash>`. A later launch classifies the
holder from OS facts only: an orphan (its Prism launch is gone) is taken over
after a 3 s notice, or after up to 5 minutes when it is installing files; a
live holder is waited for with a countdown and only a person can choose
**Stop it and continue** (after 10 minutes, or when it stops responding); an
unidentified holder is never touched and the launch continues after 30 s only
when no install journal exists. A takeover signals the stop event, waits 15 s,
re-validates pid, start time and image (this instance's
`cobble-music-updater\CobbleMusicUpdater.exe` only), terminates, reacquires,
and recovers any journal before doing anything else.

## What players see at launch

When Prism starts the updater normally, a small centered **Kewz's Cobblemon**
card appears immediately with **Checking for updates…**. It has no Windows
title bar and uses a custom animated progress indicator while GitHub is being
checked. If a signed pack update is available, the same card shows aggregate
download percentage, downloaded/total size, smoothed live speed, and ETA
across every payload part and release step, followed by the file-install count.
Already cached resume bytes advance completion without inflating the speed or
ETA estimate.

On an ordinary no-update, offline-fallback, or successful-update launch, it
briefly shows the result and closes automatically before Minecraft starts. A
Blocked result stops the Prism launch (see above), stays visible with a
**Close (20)** countdown, and closes itself after 20 seconds.

The **X** is safe at any time: while checking or downloading it cancels the
run and closes within 5 seconds (downloads resume by Range next time); while
files are being installed or recovered it rolls the install back first
("Finishing safely"), and a second X asks before a hard exit, which also stops
the Prism launch.

The GUI build also writes its own rotating diagnostic log at
`minecraft/cobble-music-updater/updater.log`; it never writes to Minecraft's
normal `logs/` directory. The blocked state tells the player to check that
file when more detail is needed.

The `--no-ui` switch is only for diagnostics and automated tests; do not put
it in Prism's normal pre-launch command.

Normal source or updater-binary releases can live in this repository without
interfering with clients. They are ignored unless they use the reserved,
signed `modpack-v<version>` release format.

### Network limits and the release-metadata cache (updater 1.2.18)

- **Idle timeouts.** Every response body read is bounded by an inactivity
  limit that resets after each successful read: 30 s for release metadata,
  60 s for payload parts. A download that keeps moving is never cut off.
- **Retries.** Transport errors, stalls, HTTP 5xx and 429 get three attempts
  in total with jittered 2 s / 5 s backoff. `Retry-After` is honoured up to
  60 s; a longer wait fails at once. Payload parts resume from the kept
  partial file with a validated `Range` request. Each retry is logged and
  the card shows "Connection stalled — retrying…" (or similar).
- **Check budget.** The release check (release list, asset lists, manifests)
  has 90 s in total. On expiry the updater takes the normal offline fallback.
- **What counts as a network failure once retries are spent** (1.2.18
  integration): `HttpRequestException` (including rate limits), timeouts
  (idle, budget, header), `HttpIOException` (body ended before its
  Content-Length), an `IOException` caused by a socket reset, and a body that
  ended cleanly below its signed size. During the check that is the offline
  fallback; after the check it launches the current pack only when offline
  launch is allowed and no install journal exists. Any other I/O error (disk
  full, a locked file) stays Blocked. The X and a later launch's stop event
  always end as a cancellation, never as an offline fallback.
- **Verified metadata cache.** Each release's signed manifest and signature
  are kept in `%LOCALAPPDATA%\CobbleMusicUpdater\<instance>\cache\releases\<release id>.json`,
  keyed by release id, tag and the manifest/signature asset id, name, size and
  `updated_at` (plus GitHub's sha256 `digest` when listed). Cached bytes are
  re-verified with the compiled Ed25519 key, re-parsed and re-validated on
  every launch exactly like downloaded bytes; an entry that fails is deleted
  and downloaded again, and entries for releases GitHub no longer lists are
  removed. The nested `assets` of the release list are used instead of one
  `/releases/{id}/assets` call per release; the paginated endpoint is used
  only when the nested list lacks the manifest, signature or a signed part.
  Steady state: **one api.github.com call and no manifest downloads** per
  launch.
- **Skipping unreachable old releases.** A release that cannot be reached
  (network only, never a verification failure) is skipped when it is older
  than the installed version and the installed state has its offered-defaults
  ledger. The newest release, the installed release, anything newer, every
  release on a fresh install, and every release for a legacy state without
  the ledger still fail the check.
- **Diagnostics.** `updater.log` records each API response's HTTP status and
  `X-RateLimit-Remaining`/`X-RateLimit-Reset`. On a GitHub rate limit (403
  with no quota left, 403 with `Retry-After`, or 429) the card says "GitHub is
  limiting update checks from this network until HH:MM — starting your
  current pack."



## Recommended Java memory settings (1.2.18)

After a successful (or offline-fallback) pre-launch run, the updater checks the
instance's Java settings against policy version 3, which is compiled into the
exe (`updater/CobbleMusicUpdater/JvmSettings/JvmPolicy.cs`): a heap floor by
physical RAM (below 11 GiB nothing changes; 8192 / 10240 / 12288 MB for the
12 / 16 / 24+ GB classes, Xms `min(4096, Xmx/2)`) and a list of JVM arguments
(G1 with later marking and a 12 % reserve, an earlier quick translator, a
512 MB code cache and a rotated `logs/gc.log`; the exact words are in
`JvmPolicy.Flags`). It acts only when something is missing; the player's own
value wins for every key, any player-chosen collector suppresses the GC group
(a lone `-XX:+UseG1GC` still gets the G1-only words), the four code cache sizes
are added only when the line has none of them, and a higher player heap is never
lowered. The one value of an earlier policy that changed
(`G1ReservePercent=15`) stays in the line; the new one goes behind it and wins.

Prism rewrites `instance.cfg` from memory whenever a launch starts or a game
starts or stops, so the file can only be edited while `prismlauncher.exe` is not
running. When something is missing and every guard passes (verified
`prismlauncher -> [powershell ->] updater` chain, Prism 10 or 11, nothing else
running under Prism, the INST_JAVA_ARGS cross-check, at most 2 attempts per
policy version and none in the last 10 minutes), the updater starts a helper
copy of itself (`--apply-jvm-settings <plan.json>`), stops the current launch
with exit code 3 ("Pre-Launch command failed with code 3." in Prism), and the
helper closes Prism (WM_CLOSE first; TerminateProcess only with no children and
no `.cfg.lock`), edits `instance.cfg` atomically in Prism's own INI format (only
`OverrideMemory`, `MinMemAlloc`, `MaxMemAlloc`, `OverrideJavaArgs`, `JvmArgs`;
backup `instance.cfg.cobble-music-jvm-<stamp>.bak`, last 3 kept) and reopens
Prism with `--launch <instance id>` through Explorer. If a game from another
instance is running, nothing is closed: the edit waits until Prism exits.
State lives in `%LOCALAPPDATA%\CobbleMusicUpdater\<instance-hash>\jvm-settings.json`.
A player opts out by creating
`minecraft/cobble-music-updater/jvm-settings.optout`. The game folder's `logs/`
directory is created on every pre-launch run because the gc log flag is fatal
without it. Design and proofs: `workspace/shared/updater0923/jvm-args/FINDINGS.md`
in the handoff hub. The fake-Prism integration harness is
`updater/JvmSettings.FakePrism/Run-FakePrismJvmIntegration.ps1` (never point it
at a real Prism folder).

## Prism Launcher's own update (1.2.29)

A friend never has to update Prism by hand. At the end of the pre-launch step
the updater compares the Prism that started it with **one pinned version that
was tried with the pack** (12.0.0 in 1.2.29), never simply the newest.

- **Older than the pin:** the game starts as always. A helper started through
  Explorer (the bootstrap waits for everything inside the launch) fetches the
  official portable zip, checks size and SHA-256, unpacks it beside the old
  program and lets the new `prismlauncher.exe --version` name itself. When no
  `prismlauncher.exe` runs and no program file is in use (a game keeps
  `jars\NewLaunch.jar` open), it exchanges the program files by renaming them
  inside Prism's folder and checks every one.
- **Prism was never closed, or the PC was switched off with it:** the next
  Play restarts Prism once, together with the memory step if that one needs a
  restart too.
- **Two kinds are changed:** portable (`portable.txt` or `UserData`) and
  installed by Setup or winget (`uninstall.exe`). Left alone with one line in
  `updater.log`: no right to write, Scoop, store package, ARM, Wine, anything
  else, and Prism older than 9.
- **Build:** the one that is installed. MSVC only when Microsoft's runtime on
  the PC is new enough and the program starts, otherwise MinGW.
- **Prism's Setup is not used.** Run silently it first starts the old
  uninstaller, which also deletes the player's desktop shortcut, ends every
  Prism on the PC, and the MSVC one asks for administrator rights.
- **Safety:** the old program stays in `backup_<old>-before-<new>` with copies
  of `prismlauncher.cfg`, `instgroups.json` and every `instance.cfg`, and is
  deleted three days later. Accounts are never opened, copied or named. A
  failure puts the old program back; an interruption is found by
  `.kewz-prism-update.json` and finished or undone at the next start. If Prism
  does not open at all, a file to double-click lies in its folder. Three
  failures end the tries for that version. The opt-out file of the memory
  settings counts here too.

A later version needs no new updater: `tools/New-PrismPin.ps1 -Version <x.y.z>`
writes and signs `updater/channel/prism.json` and `prism.sig`; commit both to
`main`. It is a document of its own because older updaters and the pinned
bootstrap read `stable.json` and `next.json` strictly.

## Only the needed bytes (1.2.30)

The payload of a release is one zip of about 90 MB: besides the few files that
changed it carries the optional mod, all first-install defaults and true
Vulkan's jars. Up to 1.2.29 a player downloaded all of it for one changed file,
and once per missed release: 1.0.103 to 1.0.112 was 816 MB for 66 MB of files.

- The zip's own list (its last bytes) is read with one HTTP Range request per
  release, all releases at once; then only the stretches with the needed files.
- **Nothing read this way is trusted.** A stretch cannot be compared with the
  signed hash of a whole part, so every file is compared with its own signed
  size and SHA-256 before it is used, and never more than that size is unpacked.
- **Anything unusual** (a server without ranges, another length, a list that is
  not a plain zip list, a wrong byte) ends it for that release, and its whole
  parts are downloaded as before.
- It is not used when half of a payload or more is needed (a first install), nor
  below 8 MB. The package then stays on the disk as before; otherwise nothing
  of it does.
- `updater.log`: "Sourcing plan: ...; 63.7 MiB to download", "Getting only what
  is needed of 1.0.111: 1 files, 26,255 of 116,476 KiB".

Code: `PayloadList.cs`, `UpdateEngine.Ranges.cs`, `ReleaseClient.DownloadStretchAsync`;
tests: `RangeTests.cs` (`CobbleMusicUpdater.Tests --ranges`).

## How long a start is held (1.2.30)

Measured on a six-core laptop processor without SHA instructions, nothing to
update: 48 s with 1.2.29, 9 s with 1.2.30.

- **Only the newest release's list** is read when that release is installed and
  its files were compared with the lists of all published releases once
  (`fullyCheckedManifest` in `state.json`). Before, every start read and verified
  every release ever published, twice; that grew with every release. A missing or
  damaged file, a leftover or a player on the first lane takes the whole way.
- **Files are compared side by side**, the largest first, on up to six cores. A
  drive that says it has to seek, or does not say, keeps one reader.
- **The two music packs** (4.8 of 7.6 GB) are compared by content when their size
  or date changed, and otherwise once a week (`large-files.json` beside the
  cache). Every mod and every other file is compared at every start.

## One player first (1.2.30)

A small fix can go to the one player with the fault before everybody gets it.
`minecraft/cobble-music-updater/lane.txt` with the single word `first` (the
server's switch writes it, nobody types it) makes this game's updater look at
one more release: the prerelease with the tag `modpack-first`.

- **Without the file** nothing more is asked and nothing changes. A prerelease
  is never "latest", and the public list only knows tags `modpack-v...`.
- **With it** the signed version there is taken when it is newer than every
  public one and not older than the installed one. It is checked like any other:
  the same key, the same manifest rules, the version tag inside the signature.
- **It cannot be fetched or checked, or preparing it fails:** the public version,
  as for everybody.
- **The version is good:** the same signed files are published under their normal
  tag. The player's folder is already right; no file is written again.
- **It is not good:** the prerelease is deleted. The game stays where it is and
  goes on with the next public version, which therefore needs a higher number.
  `cobble-music-updater/state.json` says `installedFirst` meanwhile.

The team's commands: `release.py first`, `promote` and `drop` in the handoff hub.

## Why releases are chunked

GitHub limits individual Release assets to under 2 GiB. The current Reactive
mega pack alone is about 2.42 GiB, while the older full `.mrpack` is about
3.06 GB. The publisher therefore creates 256 MiB by default
`cobble-music-payload.part###` assets. The updater reconstructs the ZIP only
after every downloaded part passes its hash.

Do not upload the monolithic mega pack or a full `.mrpack` as one GitHub
Release asset.

## Maintainer prerequisites

- PowerShell 7 on Windows
- .NET SDK 10.0.103 exactly (`global.json` disables SDK roll-forward)
- 7-Zip or NanaZip providing `7z` on `PATH`
- GitHub CLI authenticated for `Kewz4/Cobble-Music` (`gh auth login`)
- substantial local free space: staging needs the chunk files, reconstructed
  ZIP, extraction tree, and temporary rollback copies. Plan for several times
  the payload size across the repository drive and `%LOCALAPPDATA%`.

## Signing key policy

The released EXE trusts one public key identified as
`cobble-music-release-1`. Its matching private seed lives only in the
maintainer’s offline local key folder, outside this repository. Normal
publishing uses that existing seed.

Do **not** run `--generate-keypair` as a normal setup step. A newly generated
seed does not match the public key in an already distributed EXE, so clients
will correctly reject releases signed by it.

Key generation is only for an intentional initial bootstrap or key rotation:

1. generate and securely back up the new offline seed;
2. replace the compiled public key in source and rebuild the updater;
3. distribute and install the rebuilt EXE to every client; then
4. begin signing new pack releases with that new seed.

Never put a private seed in Git, Claude transcripts, cloud drives, friends’
instances, or release assets.

## Build and verify the EXE

```powershell
.\tests\Test-ManifestSignature.ps1
.\tests\Test-TransactionRecovery.ps1
.\tests\Test-UpdaterBuildReproducibility.ps1
.\tools\Build-CobbleMusicUpdater.ps1
```

The signature test uses a committed public fixture and does not require the
private key. A maintainer can add `-PrivateKey <offline-key-path>` for an
optional live signing round trip.

The reproducibility test exports one exact commit into two clean directories
with different absolute paths, performs a cold build in each and a repeated
warm build in one, then compares all three EXEs byte-for-byte and by SHA-256.
When the publisher runs it, the independently built EXEs must also be
byte-identical to the actual staged release artifact. Release builds map their
physical source root to a fixed virtual path, omit debug/PDB and Source Link
data, ignore Git revision metadata, and use the exact SDK selected by
`global.json`. The builder supplies the repository's explicit `NuGet.Config`,
uses locked versions and content hashes, disables the shared NuGet HTTP cache,
and extracts packages only under that exact source root's `updater\packages`
directory. A repeated build may reuse only its own root's cache; a distinct
source root gets a distinct cache regardless of `NUGET_PACKAGES`. The builder
also disables inherited Directory.Build/Central Package imports and rejects
implicit MSBuild inputs found anywhere above the project.
`.gitattributes` keeps text build inputs at LF in every clean checkout while
explicitly treating binaries as binary.

The builder emits:

```text
updater\dist\win-x64\CobbleMusicUpdater.exe
```

Use `-Runtime win-arm64` on an ARM Windows machine, and pass the same runtime
to the installer.

## Publish an updater-binary release

Updater binaries use their own `updater-v*` releases and are completely
separate from signed `modpack-v*` payload releases. The updater publisher
derives the release version from the single `BuildInfo.Version` constant,
requires the project version to match it, and accepts only canonical
three-part versions such as `1.2.3` (no leading zeroes or fourth component).
A new stable updater release must be strictly newer than every existing stable
`updater-v*` release; exact reruns of their own draft or published release stay
idempotent, while downgrades and alternate spellings of the same numeric
version are rejected.

The publisher resolves Git only through its own repository root, captures one
clean commit, exports the complete tree without reading live working-tree
bytes, and uses the builder, source, tests, bootstrap, SDK pin, package lock,
and NuGet configuration from that export. It builds self-contained `win-x64`,
computes the EXE's SHA-256, pins the bootstrap only when staging its immutable
verifier generation, and proves that the staged EXE is byte-identical to
independent builds of the same commit. It also creates the canonical
`updater/channel/stable.json`, signs those exact bytes with the offline release
key, and verifies the descriptor through the staged EXE. The eventual Git tag
and release target that exact commit.

First stage locally. This runs every `tests/Test-*.ps1` plus every updater
`*.Tests.csproj`, atomically refreshes the tracked bootstrap (when applicable)
and signed stable channel only after they pass, and makes no GitHub change.
The private key is read only from the maintainer-selected offline path and is
never copied into staging. Console-style test projects are executed
with `dotnet run` and must print their exact success marker; test-SDK projects
use `dotnet test`. A project that only builds without proving execution blocks
the release.

```powershell
.\tools\Publish-CobbleMusicUpdater.ps1
```

Use `-DryRun` to build and test the proposed release without changing either
the tracked bootstrap or GitHub. Release inputs must already be committed even
for a dry run because the build is intentionally sourced from an exact commit,
not the working tree. After a normal staging run, review and commit the
refreshed bootstrap and local dist artifact. GitHub modes re-check that the
same source commit and bootstrap remain bound before any remote mutation.
In particular, dry-run never creates or changes a Git ref.

Create or resume the release as a persistent draft:

```powershell
.\tools\Publish-CobbleMusicUpdater.ps1 -UploadDraft
```

Before creating or uploading that draft, the publisher reserves the exact
lightweight `refs/tags/updater-v<version>` ref at the captured source commit.
If another process races to create it, the run continues only when a re-fetch
shows the same lightweight ref and commit; an annotated tag or foreign target
blocks the release. A failed upload may therefore leave this safe tag reserved
alongside the persistent draft. Every upload boundary and the publication
PATCH revalidate it, including once immediately after publication.

Rerunning that command retains already verified assets, uploads only missing
assets, and leaves the validated release as a draft. An incomplete `starter`
asset, uploaded size/digest mismatch, unexpected or case-colliding name,
duplicate, or unknown state blocks the run; ordinary resume never deletes a
remote asset. The exact remote inventory is:

- `CobbleMusicUpdater.exe`
- `Bootstrap-CobbleMusicUpdater.ps1`

For each asset, GitHub must report `uploaded`, the exact local byte length,
and the exact SHA-256 digest. If an interrupted GitHub CLI process has
definitely stopped but left an expected-name asset in GitHub's `starter`
state, resume that existing draft with the additional recovery gate:

```powershell
.\tools\Publish-CobbleMusicUpdater.ps1 -UploadDraft -RepairStaleUploads
```

That mode validates the complete draft, exact tag target, and every asset
before each deletion. It deletes only an expected-name asset that is still
`starter`; it never deletes an uploaded mismatch or unknown state. Never use
the repair switch while another uploader may still be active.

Only after reviewing the exact draft, publish it with both explicit gates:

```powershell
.\tools\Publish-CobbleMusicUpdater.ps1 -Publish -ConfirmPublish
```

The publisher re-reads and validates the draft immediately before changing
`draft` to `false`. That fresh exact-ID GET must still report the original tag
and source commit with `draft=true` and `prerelease=false`, plus the complete
two-asset inventory. The PATCH response is not trusted: another exact-ID GET
must then report the same ID/tag/commit with `draft=false`,
`prerelease=false`, and the same complete inventory. A failed upload or
validation deliberately retains the draft so the next run can resume safely.
After the final draft/assets GET, the publisher rechecks the bound local source
commit and reserved lightweight tag, with the tag check directly adjacent to
the PATCH.
GitHub authentication comes only from the GitHub CLI credential store; no
access token is accepted or emitted. GitHub mutation modes validate the
already committed public channel/signature and do not need the private seed.

### Pre-staging a new updater (1.2.18 and later)

Without pre-staging, every updater release makes each friend's pinned
bootstrap download the new executable with Windows PowerShell 5.1 before any
window appears (a hidden, unbounded download of tens of megabytes, which is
also what floods Prism's log view). From 1.2.18 on, a running updater can
fetch the next updater itself, so friends' bootstraps never have to:

1. Stage and commit as usual, but push the release commit to a **branch**,
   not `main` (`-UploadDraft` only needs the commit to exist on GitHub).
   `main`'s `updater/channel/stable.json` must keep naming the current
   updater for now.
2. `-UploadDraft`, then `-Publish -ConfirmPublish` as above. Publishing the
   GitHub release changes nothing for friends; `stable.json` on `main` does.
3. On `main`, stage the next channel and commit only those two files:

   ```powershell
   .\tools\Publish-CobbleMusicUpdater.ps1 -StageNextChannel -NextVersion <version>
   git add updater/channel/next.json updater/channel/next.sig
   ```

   This standalone, read-only mode needs no private key. It takes the exact
   signed `stable.json`/`stable.sig` from the commit that the
   `updater-v<version>` tag names, requires them to be byte-identical to what
   this publisher writes for that version, verifies them with the bootstrap's
   pinned 1.2.7 verifier, confirms the published release carries exactly the
   signed `CobbleMusicUpdater.exe` (GitHub digest and an anonymous download),
   and refuses a version that is not newer than `main`'s stable channel or
   older than an already staged next channel.
4. Push `main`. Over the next launches, running 1.2.18+ updaters download
   the new updater in the background: HttpClient, 30-second inactivity
   timeout per read, three retries with backoff, resume by `Range`, and at
   most 15 seconds added after a successful update run, with the rest
   resuming next launch. Each accepts the file only when it is exactly the
   signed size and SHA-256 and starts with `MZ`, which is the bootstrap's
   `Test-ExactExecutable`. The card's X (or a later launch's stop event)
   ends that 15-second wait at once and starts no swap helper: a partial
   download resumes and a finished one stays staged for the next launch.
5. Later, advance stable by merging the release commit into `main`.
   `stable.json` then carries the same bytes as `next.json`. A bootstrap that
   already has the pre-staged updater sees an equal version with equal size and
   hash, so it downloads nothing. Everyone else gets the normal bootstrap
   download.

Never let `stable.json` name a pre-staged version with different executable
bytes. The pinned bootstrap refuses a reused version with different metadata
and keeps running the pre-staged exe, so those friends would stay on it.

How the swap is proven to satisfy the pinned bootstrap (`tests/Test-UpdaterPrestageBootstrap.ps1`):

- **Why a helper process.** A running .NET single-file executable cannot be
  renamed. After a rename, every later assembly load in that process fails
  (measured for plain and compressed bundles). So the updater only downloads.
  The swap is done by `prestage\swap-helper-*.exe`, a hard link to the
  current updater that runs after the updater exits.
- **Swap order.** The helper first keeps rollback copies. It then writes
  `installed-updater-channel.json` and then `.sig` with the exact signed
  `next` bytes, and finally renames the verified staged exe over
  `CobbleMusicUpdater.exe`. Each of those three is one atomic rename, and the
  helper re-verifies everything first.
- **What the bootstrap does next.** Its `Get-CachedChannel` accepts the pair
  (verified by the pinned verifier, exe matching size and SHA-256). A
  `stable.json` still naming the older updater is then "Ignoring replayed
  updater channel", and offline it keeps the cached pair. In none of these
  cases does it download or fall back.
- **Only when the bootstrap started it.** The updater pre-stages only in a
  Prism pre-launch started by Prism's PowerShell, running from the
  bootstrap's `<instance>\minecraft\cobble-music-updater\CobbleMusicUpdater.exe`,
  with the pinned verifier beside it, and when the cached channel verifies
  and names the running exe.
- **Crash between writes, online.** If the helper dies between two renames
  and the next launch is online, the bootstrap re-caches `stable.json` for the
  old exe, runs it with no download, and the swap is retried.
- **Crash between writes, offline.** If the helper dies after the cache
  rename but before the exe rename, and the next launch is offline, that one
  launch reaches the bootstrap's pinned-verifier fallback. That window can't be
  closed because the bootstrap reads two files that can't be replaced together.
  The next 1.2.18+ updater run repairs the pair from the signed descriptors
  it kept, and removes leftover helper and rollback files.

## Install into one Prism instance

```powershell
.\tools\Install-CobbleMusicUpdater.ps1
```

The installer copies the EXE into `minecraft\cobble-music-updater\`, writes
its local configuration, backs up `instance.cfg`, and enables this
instance-specific Prism pre-launch command:

```text
"$INST_MC_DIR/cobble-music-updater/CobbleMusicUpdater.exe" --instance-dir "$INST_DIR" --minecraft-dir "$INST_MC_DIR" --prism-prelaunch
```

Close Prism Launcher before running either installer. Both scripts fail before
editing `instance.cfg` while `prismlauncher.exe` is running, then check again
directly beside the final configuration write to minimize the remaining
start-between-check-and-save window. They preserve unrelated settings and
canonicalize `OverrideCommands`, `PreLaunchCommand`, and
`LogPrePostOutput` to exactly one entry each. A different nonempty pre-launch
command is still preserved unless `-Force` is deliberate.

The installers write the physical instance.cfg value with escaped quotes,
which QSettings requires to retain both spaces and quote boundaries when Prism
later saves the instance:

    PreLaunchCommand=\"$INST_MC_DIR/cobble-music-updater/CobbleMusicUpdater.exe\" --instance-dir \"$INST_DIR\" --minecraft-dir \"$INST_MC_DIR\" --prism-prelaunch

Prism waits for the pre-launch command, so Minecraft does not begin while an
update is being applied.

## First-time player setup

A player who has neither the updater EXE nor a pre-launch hook needs only one
setup action: paste the release-generated command into that instance's
**Settings → Custom Commands → Pre-launch Command** field and enable
**Override Global Settings**. They can immediately press Play. The permanent
command is a single `powershell.exe -EncodedCommand ...` invocation so Prism's
direct process launcher preserves every argument even when the instance path
contains spaces or apostrophes.

On the first Play, that command creates `minecraft/cobble-music-updater/`,
downloads the exact release bootstrap, verifies its pinned SHA-256, installs
the checksum-pinned verifier, resolves the signed stable updater channel, and
runs the verified updater before Minecraft starts. Later Plays reuse the
immutable bootstrap and verifier, check the small signed channel documents,
and download an updater EXE only when its authenticated version advances or
the installed copy needs repair. Offline checks retain the last verified EXE.

The permanent command deliberately leaves `instance.cfg` alone while Prism is
running. The bootstrap's `-PrismPreLaunch` mode writes only its own
`minecraft/cobble-music-updater/updater.json`, then waits for the updater to
finish. This avoids racing Prism's in-memory settings while still making the
very first Play perform the pack update.

### Existing 1.0.5 players

Release 1.0.5 installed updater 1.2.3 and a short pre-launch command that runs
the local EXE directly. That updater predates the signed stable updater channel
and cannot replace itself. A 1.0.5 player must therefore replace the entire old
`"$INST_MC_DIR/cobble-music-updater/CobbleMusicUpdater.exe" ...` entry with the
current release-generated `powershell.exe ... -EncodedCommand ...` line once.

On the next Play, the permanent command verifies and installs updater 1.2.7,
then applies the signed 1.0.6 baseline. The player does not need to delete the
old updater, reinstall the Prism instance, or change the command again for
ordinary future updater releases.

Generate the exact friend-facing command only after the updater release
bootstrap has its final checksum:

```powershell
.\tools\New-CobbleMusicPrismBootstrapCommand.ps1 `
  -BootstrapVersion 1.2.7 `
  -ExpectedBootstrapSha256 '<SHA-256 of the published Bootstrap-CobbleMusicUpdater.ps1>'
```

Copy the one output line verbatim. Friends do not run this generator and do
not need a terminal, script download, instance-path substitution, or any
second setup step; they paste its output directly into Prism's Pre-launch
Command field.

The separately published bootstrap also retains a manual installer mode for
an owner who wants to close Prism and replace the field with the short direct
EXE command. In manual mode it:

1. verifies the selected Prism instance has `instance.cfg` and `minecraft/`;
2. downloads the exact `updater-v1.2.7` verifier and checks its SHA-256;
3. installs it at `minecraft/cobble-music-updater/CobbleMusicUpdater.exe`;
4. writes only the updater's own `updater.json` (backing up an existing one);
   and
5. backs up `instance.cfg` and adds the instance-specific Prism pre-launch
   command above.

The bootstrap refuses to replace a different existing Prism pre-launch command
unless the player deliberately reruns it with `-Force`. It does not touch
saves, `options.txt`, `servers.dat`, logs, or resource-pack selections.

For that optional manual path, after the bootstrap asset has been downloaded from
[updater-v1.2.7](https://github.com/Kewz4/Cobble-Music/releases/tag/updater-v1.2.7),
the player can paste this into PowerShell, replacing the example instance path:

```powershell
$uri = 'https://github.com/Kewz4/Cobble-Music/releases/download/updater-v1.2.7/Bootstrap-CobbleMusicUpdater.ps1'
$path = Join-Path $env:TEMP 'Bootstrap-CobbleMusicUpdater.ps1'
$expected = '56E39784A1470E5BF2923820AB9D96D6E88474FD679540B85C2B65387CD4301A'
Invoke-WebRequest -Uri $uri -OutFile $path
if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expected) { throw 'Bootstrap checksum mismatch.' }
Unblock-File -LiteralPath $path
& $path -InstanceDirectory 'C:\Program Files\Prism Launcher\instances\<your instance name>'
```

This optional manual form intentionally is **not** an `irm | iex` command. The
script is downloaded, verified by a pinned checksum, and only then run.

### Lite mode lists (updater 1.2.22)

Pass the lite profile with `-PerformanceProfileManifest <file.json>`; the file holds the `performanceProfiles`
object:

```json
{ "lite": {
    "revisionId": "lite-1.0.61-v2",
    "detection": { "cpuSingleThreadBelow": 2500, "gpuScoreBelow": 13000 },
    "disabledMods": ["mods/<exact managed jar>.jar"],
    "removedPackIds": ["file/<pack>.zip"],
    "settings": [ { "path": "config/sodium-options.json", "format": "json", "key": "quality.leaves_quality", "value": "\"FAST\"" } ] } }
```

The two lines are whole numbers (1-100000 and 1-1000000) against the updater's built-in tables; 2500 / 13000 is the
hwdb track's recommendation (Jim's Ryzen 7 2700 + RTX 3050 lite on both, DONGLORD9000's 5800X + RTX 3080 full on
both, Kewz's i7-10750H + laptop RTX 2070 Super full by 4% and 1.6%). The Core module validates the file
(`ConvertTo-CobblePerformanceProfiles`, the same rules as the updater's `PerformanceProfilePolicy`), refuses the join
fix in `disabledMods`, and - with `-ModsDirectory`, which the publisher always passes as the source tree's `mods` -
runs `Get-CobbleLiteModListProblems`, the same critical/library/`depends` rule as the updater's `LiteModGuard`, over
the tree's jars. It then embeds the file and raises `minimumUpdaterVersion` to 1.2.22. The publisher refuses to stage
when the signed stable channel serves an older updater than the release requires, and refuses a source instance that
is itself in lite mode (a `performance-state.json` with content or any `mods/*.jar.disabled`), so a lite PC's
disabled jars can never become the pack. Before publishing, `CobbleMusicUpdater.Tests --check-performance-profile
<signed manifest> <profile.json> <seed dir> <profile dir> <preview dir> [<extra jar>...]` runs the file through the
updater's own validation, prints every setting's current value, writes the filtered Packed Packs profiles a lite PC
will get, checks the tree's mod jars against the signed manifest, runs `LiteModGuard` over the tree plus the extra
jars (for example the join fix before it is in the tree), and prints the verdict for Jim, DONGLORD9000 and Kewz's PC.

### True Vulkan lists (updater 1.2.24)

Pass the lists with `-RendererSetsPath <lists.json>`. The file has the form of `TRUE-VULKAN-LISTS.json`: `remove` and `add`,
each entry with `file`, `size` and `sha256`, and for `add` also `source`, the jar itself. A relative `source` is looked for
from the list's own folder upwards, or from `-RendererSetsSourceRoot`; other fields are ignored.

```powershell
.\tools\Publish-CobbleMusicRelease.ps1 -Version 1.0.81 -BaseVersion 1.0.80 -SourceMinecraftDir $source `
  -RendererSetsPath <hub>\project-k\orion\true-vulkan-20261222\TRUE-VULKAN-LISTS.json
```

`Read-CobbleRendererSetList` stops the release on any difference: a file to take out that is not exactly this release's file
(name, size, SHA-256), a jar to put in whose bytes are not the listed ones, a jar the release already lays, anything that is
not a plain jar in `mods/`, or two jars that would carry the same mod id after the swap. The jars go into the payload of
every release that passes the parameter; a later release without it brings everybody back to the standard set. The manifest
is checked again after signing and at `-ResumePublish`. The publisher refuses a source instance that has true Vulkan laid.
Publish updater 1.2.24 first: until the stable channel serves it nobody is offered the set (the publisher says so).

## Publish a pack update

The canonical source is the current live client, not Claude’s stale `1.0.3`
`.mrpack` or its retained `mrpack\` folder. `-SourceMinecraftDir` is mandatory
when staging and has no default, so the operator must name the intended
instance explicitly. The publisher also requires an explicit mode so
accidentally omitting a base version cannot upload the entire pack.
Release and base versions use exactly `major.minor.patch` with no leading
zeroes (for example, `1.0.5`); four-component variants are rejected.

The modpack publisher never builds or loads the updater from the current C#
working tree. Signing and verification use only
`updater\dist\win-x64\CobbleMusicUpdater.exe`. A separate immutable local
verifier must match the committed 1.2.7 bootstrap pin; it authenticates the
public stable channel, whose signed version, byte length, and SHA-256 must then
match the distributed EXE. The EXE is held read-locked from checksum
verification through each signer or verifier process. Keep the private signing
key outside the Minecraft source, every managed source root, and
`release-output`; the publisher rejects those locations before it inventories
a single source file.

Release `1.0.5` is a sanitized recovery baseline: it replaces the unsafe 1.0.4
inventory, excludes generated browser/cache/index data, and performs the
reviewed exact-hash legacy cleanup. Build it explicitly from the canonical
client:

```powershell
$source = 'C:\Program Files\Prism Launcher\instances\<canonical instance>\minecraft'
.\tools\Publish-CobbleMusicRelease.ps1 -Version 1.0.5 -FullBaseline `
  -SourceMinecraftDir $source `
  -LegacyCleanupManifest .\release-manifests\legacy-through-1.0.4-cleanup.json
```

Normal later releases are signed schema-v2 deltas. They download the prior release's
manifest and detached signature, verify the signature with the updater's
compiled-in public key, require the requested base/version binding, and compare
that complete signed file set with the canonical live client. The source
updater state must itself match the exact signed base version/hash/inventory:

```powershell
.\tools\Publish-CobbleMusicRelease.ps1 -Version 1.0.6 -BaseVersion 1.0.5 `
  -SourceMinecraftDir $source
```

Updater 1.2.10 can move a path from managed `files` into player-owned
`seedFiles` in a schema-v2 delta. The publisher requires the exact signed base
identity in `legacyCleanup` and requires the path in `reofferSeedPaths`. An
unchanged official file is refreshed as the new seed, while a locally modified
copy survives and simply becomes player-owned. Older updater generations used
a full schema-v1 baseline for this transition. For example, the 1.0.6
settings/Axiom ownership migration was staged with:

```powershell
.\tools\Publish-CobbleMusicRelease.ps1 -Version 1.0.6 -FullBaseline `
  -SourceMinecraftDir $source
```

After that baseline established the original ownership model, later releases
returned to schema-v2 deltas.

A corrective delta may safely restore particular missing defaults without
overwriting existing player copies:

```powershell
.\tools\Publish-CobbleMusicRelease.ps1 -Version 1.0.10 -BaseVersion 1.0.9 `
  -SourceMinecraftDir $source `
  -ReofferSeedFiles @(
    'config/packed_packs/profiles/resourcepacks/Default.profile.json',
    'config/packed_packs/profiles/resourcepacks/Realistic.profile.json'
  )
```

Every re-offered path must also exist in the signed `seedFiles` inventory, must
pass the ordinary seed allowlist, and requires updater 1.2.9 or newer. The
feature is deliberately unavailable to schema-v1 baselines.

To use reviewed local copies of the base assets, supply both paths:

```powershell
.\tools\Publish-CobbleMusicRelease.ps1 -Version 1.0.6 -BaseVersion 1.0.5 `
  -SourceMinecraftDir $source `
  -BaseManifestPath .\reviewed-base\cobble-music-update.json `
  -BaseSignaturePath .\reviewed-base\cobble-music-update.sig
```

Local copies do not bypass GitHub identity checks. The publisher still locates
the currently published, non-draft `modpack-v1.0.5` release through GitHub's
API and requires the local manifest and signature raw sizes/SHA-256 hashes to
match their exact `uploaded` release assets. A locally signed but unpublished
or replaced base is rejected so the resulting delta cannot reference an
unreachable chain. Both base files are read-locked before this comparison; the
same captured manifest bytes are signature-verified, parsed, and hashed into
the delta's `base.manifestSha256`, and that exact manifest/signature hash pair
is the pair revalidated at the final publication boundary.

A v2 manifest still carries the complete authoritative `files` state. Its
`payloadFiles` contains only changed/new files, while `deletedFiles` contains
the exact old path, size, and SHA-256 from the signed base. A deletion-only
release is valid and has no ZIP or part assets; raw v2 JSON may omit the
optional `payload` property entirely. Case/Unicode-colliding paths, unsafe
updater paths, stale or equal versions, incomplete differences, and case-only
renames are rejected before signing.
Only approved top-level mod/resource-pack artifacts are inventoried. Nested
`mods`/`resourcepacks` runtime directories, MCEF cache/libraries, generated
`.index` data, browser tab state, backup files, and VCS/workspace metadata are
never distributable. Reviewed `.rpo` sidecars appear only as explicit source
file entries, and the final authoritative manifest is checked again before
signing.
The staging/resume validators mirror updater 1.2's schema rules: a v1 baseline
must declare a canonical supported `minimumUpdaterVersion` and cannot carry
delta-only fields, while v2 cannot use path-only `deletePaths`. Truly absent
legacy collection properties receive the runtime model's empty-list defaults;
an explicit JSON `null` for any required collection is different and is
rejected exactly as the distributed updater rejects it.

The publisher inventories immutable `files` separately from create-only
`seedFiles`. `options.txt` and the reviewed safe `config/` tree are seeds, so
vanilla keybind/video/sound settings plus FancyMenu, Iris, Sodium, Voxy,
particle/fog, camera, zoom, Atmospherics, and mod defaults can reach a player
without becoming integrity-enforced afterward. Reviewed files under
`release-defaults/` sanitize mutable state, such as removing per-player Reactive
Music home coordinates and comments/timestamps from the initial Iris choice.
PackedPacks configuration and the `Default`/`Realistic` profiles also come from
reviewed templates; its generated `config/packed_packs/__version.json` is never
seeded into a release. Generated caches, numbered backups, ETF warning state,
Sodium's machine fingerprint, Spark runtime files, Jade's username cache,
Cobbreeding's generated encryption key, Zoomify residue, MCBrowser tab state,
and both known DreamDisplays service-config names are excluded from automatic
and explicit source collection. Only the music bridge, pack-version marker,
Log Begone policy, and resource-pack policy remain managed configs. Staging
also requires that the canonical DEV pack-version marker exactly match the
requested target version.
Shaderpack ZIPs and folders are managed pack content and therefore receive
normal signed updates and repairs. Top-level Iris `.txt` option sidecars are
create-only player settings, so later shader-option edits do not trigger a
repair or download. Every current top-level Axiom JAR is automatically removed
from the immutable inventory and added to the create-only inventory. Historical
seed releases require updater 1.2.6 or newer; releases using the one-time
migration ledger require updater 1.2.8, corrective re-offers require updater
1.2.9, and exact seed refreshes, managed-to-seed transitions, or Iris selector
migrations require updater 1.2.10. The one-time conditional `options.txt`
migration requires updater 1.2.11. The payload ZIP is checked against the
exact union of its managed payload files and seed files before signing.

Review `release-output\1.0.5\cobble-music-update.json`, its signature, and all
generated part hashes. Staging makes no GitHub change. Payload parts default to
256 MiB; the temporary combined ZIP is removed immediately after splitting so
staging does not retain a second full copy. One release may contain at most 997
payload parts: the manifest and detached signature consume the other two slots
of the publisher's 999-asset safety ceiling. If splitting would produce 998
parts, staging stops before signing; use a larger reviewed chunk size or reduce
the payload.
Before hashing or splitting that ZIP, the publisher streams every archive entry
and requires its canonical path, uncompressed size, and SHA-256 to exactly
match `payloadFiles`, with no duplicate, extra, or missing entries. This catches
a source file that changes after the initial inventory but before archiving.
Resume also streams the retained part files in their signed order, validating
each part and the concatenated payload's exact signed size/SHA-256 without
reconstructing or retaining another full ZIP.
The manifest and detached signature are opened as read-locked byte snapshots
before signature verification. Those same exact bytes are parsed, hashed for
the expected asset inventory, and held against replacement through upload;
their signature and hashes are checked again at every remote mutation boundary.
The manifest limit is exactly 8 MiB and the detached-signature limit is exactly
64 KiB, inclusive, matching updater 1.2; one additional byte is rejected before
verification, signing-resume, or upload.

After review, publish that **exact existing staging**:

```powershell
.\tools\Publish-CobbleMusicRelease.ps1 -Version 1.0.5 `
  -ResumePublish -ConfirmDistributionRights
```

Publishing creates a persistent draft before uploading. A retry reuses every
already-finalized asset whose name, size, and GitHub SHA-256 digest matches the
signed staging and uploads only missing assets. Unexpected, incomplete, or
mismatched assets stop the run; the release becomes public only after the
remote inventory matches exactly. `-Publish -ConfirmDistributionRights` may
instead stage and start that same draft workflow in one run.
Immediately before `draft=false`, the tool re-fetches the target release by
its original API ID and revalidates that same ID, reserved tag, draft and
prerelease state, and complete exact asset inventory. It then postvalidates the
same ID/tag in public state with the same inventory; a tag that was deleted,
recreated, retargeted, or otherwise changed is never patched through stale
state.

Updater 1.2 reads at most five 100-item GitHub release-index pages and treats a
full fifth page as unsafe truncation. Before publication, the publisher fully
scans the authenticated release index and permits the new public release only
when it would leave at most 499 non-draft releases in total; public prereleases
consume slots too. That prospective scan occurs before a final exact-ID
draft/assets re-fetch, leaving that identity snapshot directly adjacent to the
PATCH. The publisher repeats the count after the exact-ID publication check.
Drafts do not consume player-visible slots, but are still traversed so tag
uniqueness checks cannot miss a reserved draft beyond the updater's public scan
window.

Before any GitHub mutation, the publisher additionally requires the local
pinned updater EXE to match the exact `uploaded` size and GitHub SHA-256 digest
on the currently published, non-prerelease `updater-v1.2.7` release. It checks
that dependency again immediately before making the modpack draft public. For
a v2 delta it also re-fetches the stable base release at that final boundary
and requires both base manifest and signature to match the identity captured
during staging/resume. A replaced, unpublished, or incomplete dependency
leaves the delta draft private.

If an interrupted GitHub CLI process has definitely stopped but left an asset
in GitHub's incomplete `starter` state, recovery requires an additional,
explicit switch:

```powershell
.\tools\Publish-CobbleMusicRelease.ps1 -Version 1.0.5 `
  -ResumePublish -RepairStaleUploads -ConfirmDistributionRights
```

Before deleting anything, that mode validates the complete draft. Immediately
before every deletion it re-fetches the exact release by ID and revalidates its
tag, draft/prerelease state, and complete asset inventory. It deletes only the
same exact expected-name asset while its API state is still `starter`; if that
asset finished uploading or was replaced meanwhile, the old candidate is
skipped. Any uploaded size/digest mismatch, unexpected or case-colliding name,
duplicate, unknown state, or missing asset ID blocks the entire repair. Never
use the switch while another `gh` upload process is active.

Only publish after confirming permission to redistribute **every** third-party
mod, music track, sound asset, and configuration in the payload. The tool
publishes only the signed manifest, detached signature, and chunks; it never
reads Claude scratchpads or old `.mrpack` output.

> **Updater prerequisite:** schema-v2 deltas declare
> `minimumUpdaterVersion: 1.2.0`. Do not publish the first v2 delta until the
> updater release that understands base chains, `payloadFiles`, and exact
> `deletedFiles` has been installed for players. Updater 1.1.x supports the
> full schema-v1 baseline only.

### Clean first-run migration

Later releases automatically remove files that an earlier signed updater
release managed but no longer contains. For a friend migrating from a manual
or legacy pack, the updater will not broadly delete unknown mods or resource
packs. That would be unsafe.

Instead, create a reviewed JSON array containing only known legacy files and
their exact old size/hash, then pass it as `-LegacyCleanupManifest`:

```json
[
  {
    "path": "resourcepacks/old-music-pack.zip",
    "size": 123456,
    "sha256": "64-lowercase-hex-characters"
  }
]
```

The signed release deletes one of those files only if the friend’s local copy
still matches exactly. Changed or unknown files remain untouched. Build this
mapping from a reviewed known baseline, not guesses about a friend’s disk.

## Friend installation and updater-binary upgrades

Give friends only the release-generated permanent command and approved setup
instructions—never the private signing seed. Their Prism instance must be
writable; a user-writable Prism location is easiest.

The updater cannot replace its own running EXE, so the immutable bootstrap runs
first and owns updater-binary upgrades. For an ordinary updater release,
publish the newer immutable updater asset and atomically advance the signed
stable channel descriptor and signature. Existing permanent commands fetch
that channel on Play, authenticate its version, release tag, byte length, and
SHA-256 with the pinned verifier, then atomically replace the runnable EXE
before starting it. Players do not change their Prism command.

A signing-key or verifier trust-root rotation, or an incompatible stable-channel
protocol change, is a deliberate migration and may require a new permanent
command. If channel retrieval or verification fails, clients retain and run
their last verified compatible updater instead of adopting untrusted bytes.

## Claude workflow

Claude may prepare a sanitized `HANDOFF.md` or a PR with source changes, but
it never directly controls player machines or GitHub releases. After review,
ask Codex to audit, build, stage, and publish a version. Only a signed
`modpack-v*` GitHub Release becomes an update that friends can receive.
