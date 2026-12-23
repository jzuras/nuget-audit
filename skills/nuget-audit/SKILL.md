---
name: nuget-audit
description: |
  Run the nuget-audit zero-trust workflow for a .NET project. Use when the user
  asks to audit NuGet packages, set up zero-trust NuGet, run nuget-audit, or
  enforce NuGet package trust. Also use, in a project that already uses
  nuget-audit (a TrustConfig.json is present), whenever a NuGet package is added,
  updated, or version-bumped, a packages.lock.json is regenerated, or a
  build/restore fails on a trust, recency, or lock issue — e.g. NU1004, a
  recency-gate failure, or before running dotnet restore --force-evaluate.
  Trigger phrases: "nuget-audit", "audit nuget packages", "zero-trust nuget",
  "set up nuget trust", "nuget package audit", "update a NuGet package", "bump
  package version", "regenerate packages.lock.json", "force-evaluate", "NU1004",
  "trust a recent package".
---

# NuGet Audit Skill

Enforce the zero-trust NuGet workflow using the `nuget-audit` global tool.

---

## Prerequisites

The `nuget-audit` tool must be installed. If any command below
returns "command not found", stop and tell the user to install it first:
`dotnet tool install -g nuget-audit`.

---

## Determine Mode: New vs. Ongoing

Check whether `TrustConfig.json` exists in the solution root.

- **Missing** → New project setup (run full init flow below)
- **Present** → Ongoing use (skip to Ongoing Audit)

---

## New Project Setup

### Step 1 — Init

```bash
nuget-audit init --path "<solution-root>"
```

Read the output. Note the default trusted owners added (`Microsoft`,
`dotnetfoundation`, `aspnet`). Note the next steps printed by the tool and
follow them — they are the authoritative workflow for this version of the tool.

### Step 2 — Package List

```bash
nuget-audit audit --package-list --path "<solution-root>"
```

The output groups packages into three sections. Work through each:

#### Prefix-verified packages (untrusted owner)

These packages hold nuget.org prefix reservation but their owner is not yet in
`trustedOwners`. For each distinct owner listed at the bottom of this section:

Present two options to the user:
- **Owner trust**: Add the owner name to `trustedOwners` — trusts all current
  and future packages from that owner. Simpler, but owner-level granularity.
- **Pin by version**: Add each package individually to `trustedPackages`.
  Tighter — locks to exact versions, so any update requires explicit re-approval.

Wait for the user's decision per owner, then apply with:
```bash
# Owner trust:
nuget-audit trust-owner <owner> --path "<solution-root>"

# Pin by version (repeat for each package):
nuget-audit trust-package <id> <version> --path "<solution-root>"
```

#### Unverified packages

These have no nuget.org prefix reservation — they cannot be owner-verified.
**Treat these with extra scrutiny.** For each one:

1. Run `dotnet nuget why <project.csproj> <PackageId>` to show the full
   dependency chain. Show the user this output.
2. Explain: this package has no prefix reservation, meaning any nuget.org
   account could publish a package with a similar name.
3. Ask the user explicitly whether to pin it. Do not assume trust.
4. If approved, pin it:
   ```bash
   nuget-audit trust-package <id> <version> --path "<solution-root>"
   ```

#### Clean up placeholder

The `EXAMPLE.PACKAGE` placeholder is removed automatically the first time
`trust-package` adds a real entry — no manual editing needed.

### Step 3 — Run Full Audit

```bash
nuget-audit audit --path "<solution-root>"
```

If packages still appear needing review, repeat Step 2 for the remaining ones.

#### Recently published packages (recency gate)

Recency is a **hard gate**, not an informational note. Any package version
published within `recentDaysThreshold` days (default 14) **fails the audit** —
the tool exits non-zero — regardless of trust status, even from a trusted
publisher. Unaccepted recent versions are listed in a *Recently published
(unaccepted)* section on a plain `audit` run (no `--verbose` needed).

For each unaccepted recent package:

1. Show the user the package, version, and what pulls it in (the audit output
   lists the dependency chain).
2. Explain that a freshly published version is the highest-risk window for a
   supply-chain compromise — a compromised account can push a bad new version
   of an otherwise-trusted package.
3. Ask the user whether to accept this specific version now, or wait until it
   ages past the window. Do not accept on the user's behalf.
4. If approved, accept it (a `--note` is required and recorded as an audit trail):
   ```bash
   nuget-audit trust-recent <id> --version <version> --note "why you accept it" --path "<solution-root>"
   ```
   This is network-backed: it always writes a `trustedRecent` acknowledgment, and
   if the package is not already trusted (by owner or package) it also adds a
   `trustedPackages` entry so the version passes both the recency and trust gates.
   The acknowledgment is version-pinned, so it self-expires once that version ages
   past the window.

To prune acknowledgments that are no longer needed (versions aged past the window,
or no longer referenced), run:
```bash
nuget-audit trust-recent --clean --path "<solution-root>"
```
Dangling entries (accepted for recency but the package is still untrusted) are
flagged, not removed.

### Step 4 — Implement All Advisories

The tool surfaces advisories in the audit output. Implement every advisory it
raises — they are all part of the zero-trust workflow. Common ones:

#### Lock files

```bash
nuget-audit explain lock-files
```

Follow the steps printed. In summary:
1. Add to `Directory.Build.props`:
   ```xml
   <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
   <RestoreLockedMode>true</RestoreLockedMode>
   ```
2. Run: `dotnet restore --force-evaluate`
3. Commit the generated `packages.lock.json` file(s) alongside
   `Directory.Build.props`.

> **Build configuration mismatch is the most common cause of NU1004.**
> The SDK injects different packages in Debug vs. Release (e.g. Blazor WASM injects a
> hot-reload package in Debug only). Always generate and commit `packages.lock.json`
> from the CLI in the same configuration CI uses:
> `dotnet restore --force-evaluate -p:Configuration=Release`
> (`dotnet restore` has no `--configuration`/`-c` switch — that's a build/test/publish flag;
> pass the configuration as an MSBuild property instead, or just let `dotnet build -c Release`
> do the restore.)
> Pin the SDK in `global.json` to prevent patch-version drift across machines.
> For demo/tooling projects that don't need strict locking, override
> `<RestoreLockedMode>false</RestoreLockedMode>` in the individual `.csproj` with a
> comment. See the nuget-audit Zero-Trust Workflow page (lock file section) for details.

#### Other advisories

For any advisory not listed here, run:
```bash
nuget-audit explain <topic>
```
Follow the printed instructions.

### Step 5 — Update .gitignore

Add `.nuget-audit-ok` to the project's `.gitignore`. This is a machine-local
sentinel file — it must not be committed.

### Step 6 — Final Audit

```bash
nuget-audit audit --path "<solution-root>"
```

Confirm: 0 packages needing review, 0 unaccepted recently-published packages,
0 vulnerabilities, 0 deprecated, and no remaining advisories. Report the summary
counts to the user.

---

## Ongoing Audit

When `TrustConfig.json` already exists:

```bash
nuget-audit audit --path "<solution-root>"
```

- If clean: report summary and stop.
- If packages need review: follow Step 2 above for each new package.
- If a package fails the recency gate (listed under *Recently published
  (unaccepted)*): follow the "Recently published packages" subsection under
  Step 3 — review it with the user and accept the version with `trust-recent`
  if approved.
- If advisories appear: implement them (Step 4).

---

## Saving Output to a File (CSV / JSON)

`audit`, `preview-restore`, and `preview-update` all accept `--format` and `--output`:

```bash
nuget-audit audit --path "<solution-root>" --format json --output audit.json
nuget-audit preview-restore --path "<solution-root>" --format csv --output restore.csv
nuget-audit preview-update <id> --version <ver> --path "<solution-root>" --format json --output update.json
```

- `--format` is `table` (default, human-readable console), `csv`, or `json`.
- `--output <file>` writes the result to a file and **requires `--format csv` or `--format json`**
  (the `table` format cannot be written to a file).
- In `csv`/`json` mode all three commands print **only** the structured payload to stdout (no
  summary, advisories, or hints), so a shell redirect (`> out.json`) also produces clean, parseable
  data. **Prefer `--output <file>` anyway**: it validates the target directory and fails with a clear
  error (instead of leaving a half-written file), prints where it wrote, and keeps any diagnostics on
  stderr. Never redirect the default `table` output as data — it is colored, human-formatted text.
- `json` is the full-fidelity format (structured object with metadata); `csv` is a flat
  row-per-package table. Use these when the user wants a report, an artifact, or data to feed to
  other tooling.

---

## Checking for Available Updates

To see which packages have newer versions available:

```bash
# Direct dependencies only (matches what Visual Studio shows)
dotnet list package --outdated

# Include transitive dependencies
dotnet list package --outdated --include-transitive
```

This surfaces candidates only — do not update directly from this output.
For each package you want to update, run the preview step first:

```bash
nuget-audit preview-update <package-id> --version <new-version> --path "<solution-root>"
```

Review the dependency graph impact, then proceed with the update only if
the result is acceptable. If new transitive packages appear, treat them as
new packages requiring trust review (Step 2) before building.

---

## Before Restoring a Fresh Clone

When cloning a repo via the git CLI (not Visual Studio — VS restores
automatically on open), preview the dependency graph before restoring:

```bash
nuget-audit preview-restore --path "<solution-root>"
```

Review the output for any packages that would be new or changed relative to
what is in `TrustConfig.json`. If new untrusted packages appear, resolve them
before running `dotnet restore`.

Preview resolves an approximation, not the real restore graph (see
"Preview resolves an approximation" below), so always confirm with
`nuget-audit audit` after the real restore — audit is the authoritative view.

---

## Before Updating a Package

When the user wants to update a NuGet package, run a preview first:

```bash
nuget-audit preview-update <package-id> --version <new-version> --path "<solution-root>"
```

Show the dependency graph impact. If new transitive packages appear, treat them
as new packages requiring trust review before proceeding.

Note: the `preview-update` recently-published list is explicit for all packages
regardless of trust status — no `--verbose` flag needed, unlike `nuget-audit audit`
which requires `--verbose` to list recently published verified packages.

---

## Preview resolves an approximation — `audit` is the source of truth

`preview-restore` and `preview-update` do **not** restore the real project. They resolve a
**synthetic project** the tool reconstructs from the `<PackageReference>` lines it parses,
under the base `Microsoft.NET.Sdk`, with `Directory.Build.*` and the lock file deliberately
isolated. That is what keeps preview safe and fast — but it also means the preview graph can
**diverge from what a real restore produces, in either direction**:

- **Preview can miss packages** the real build pulls in: SDK- and workload-implicit
  references (e.g. a `Microsoft.NET.Sdk.Web` project injects packages the base SDK does not),
  packages declared in `Directory.Build.props`/`.targets`, `<GlobalPackageReference>` entries
  in `Directory.Packages.props`, and packages added by an `<Import>`ed `.props`/`.targets`.
- **Preview can differ on versions** because the target framework (only the first TFM is
  used), build configuration, `RuntimeIdentifier`, reference `Condition`s, and CPM transitive
  pinning are not reproduced.
- **Preview can over-report** too: because reference `Condition`s are not evaluated, it may
  show a package the real build would exclude.
- Preview ignores the lock file by design, so it shows the would-be graph, not the currently
  locked one.

So **a clean preview is not a guarantee of a clean audit.** Always run `nuget-audit audit`
after the real restore and treat it as the authoritative, full-solution view.

---

## Executable content (the `Exec` column)

Most NuGet packages are passive libraries — they run only when your code calls
them. Packages with **executable content** are different: they run
**automatically during your build, independent of your code.** A compromised
package with executable content therefore has code execution on the developer's
machine and in CI, which is why the audit flags it in a dedicated `Exec` column.

The column appears only when at least one package has data to report. Its labels:

| Label | Meaning |
|-------|---------|
| `MSBld` | MSBuild `.targets`/`.props` — run during build with full access to the source tree, environment variables, and network. |
| `Alyzr` | Roslyn analyzer — runs **inside the compiler** on every build. |
| `Tools` | .NET CLI tools bundled with the package. |
| `-` | The package was inspected in the local cache and has **no** executable content (confirmed clean). |
| `?` | The package was **not** in the local cache, so its content could not be inspected. Do not read this as "clean" — it means "unknown." |

Multiple labels can appear together (e.g. `MSBld,Alyzr`). Exact-mode
`preview-restore` / `preview-update` also surface these labels on added/changed
packages, so a newly introduced build-time execution surface is visible before
you restore or update.

**Preview surfaces exec content without building.** Exact-mode `preview-restore` /
`preview-update` resolve and download into a throwaway temporary cache (never your real
global package cache) and **never build**, so they can show a package's build-time
execution surface and its publishers before you commit to a real restore or update. The
cache is deleted afterward.

This is a convenience for inspecting the *package* surface cheaply — it is **not** a
safety check on untrusted project code. Preview does not inspect the project's own MSBuild
files (`.csproj` / `Directory.Build.*` / imported `.targets`), and those **do execute
during a real `dotnet restore`**. So preview cannot certify that cloning-and-restoring an
unknown repo is safe. To vet genuinely untrusted code, run it in a sandbox (container / VM,
no credentials) — `nuget-audit` is a provenance-and-policy enforcer, not a malware scanner
or a sandbox substitute.

One caveat on the exec scan: it covers build/restore-time execution only — a payload that runs
at application runtime (e.g. when a type is instantiated) is outside what the tool inspects.

**What to tell the user when a package shows exec content:**

1. Executable content is **not inherently malicious** — most build-tooling
   packages (test SDKs, source generators, analyzers) legitimately ship it.
2. But it widens the trust surface: a bad version of this package runs code at
   build time, not just when called. Treat it with extra care.
3. Before trusting or updating such a package, verify its trust status, confirm
   the publisher, and consider whether the package is truly necessary — especially
   when the `Exec` content is newly introduced by a version change.

For the full explanation, run `nuget-audit explain exec-content`.

---

## Key Behaviors

- **Never assume trust** — always ask the user before adding any entry to
  `trustedPackages` or accepting a recent version with `trust-recent`.
- **Recency is a hard gate, not a warning** — a version within
  `recentDaysThreshold` fails the audit until the user explicitly accepts it via
  `trust-recent`; never describe recent packages as "not failures."
- **Unverified packages require explicit justification** — run `dotnet nuget why`
  and show the chain before asking.
- **Executable content widens the trust surface** — when a package shows an
  `Exec` label (`MSBld`/`Alyzr`/`Tools`), tell the user it runs code at build
  time; a `?` means "not inspected," not "clean." See the Exec-column section.
- **Follow the tool's printed instructions** — `nuget-audit init` and
  `nuget-audit explain <topic>` print authoritative next steps for the installed
  version; follow them rather than relying solely on this skill's static content.
- **All advisories get implemented** — do not skip or defer advisory steps.
