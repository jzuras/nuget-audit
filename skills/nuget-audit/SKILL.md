---
name: nuget-audit
description: |
  Run the nuget-audit zero-trust workflow for a .NET project. Use when the user
  asks to audit NuGet packages, set up zero-trust NuGet, run nuget-audit, or
  enforce NuGet package trust. Trigger phrases: "nuget-audit", "audit nuget
  packages", "zero-trust nuget", "set up nuget trust", "nuget package audit".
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

If `--verbose` output shows recently published packages (within the
`recentDaysThreshold`), show the list to the user as an informational note —
these are not failures, just higher-risk due to recency.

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

Confirm: 0 packages needing review, 0 vulnerabilities, 0 deprecated, and no
remaining advisories. Report the summary counts to the user.

---

## Ongoing Audit

When `TrustConfig.json` already exists:

```bash
nuget-audit audit --path "<solution-root>"
```

- If clean: report summary and stop.
- If packages need review: follow Step 2 above for each new package.
- If advisories appear: implement them (Step 4).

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
automatically on open), preview the full dependency graph before restoring:

```bash
nuget-audit preview-restore --path "<solution-root>"
```

Review the output for any packages that would be new or changed relative to
what is in `TrustConfig.json`. If new untrusted packages appear, resolve them
before running `dotnet restore`.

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

## Key Behaviors

- **Never assume trust** — always ask the user before adding any entry to
  `trustedPackages`.
- **Unverified packages require explicit justification** — run `dotnet nuget why`
  and show the chain before asking.
- **Follow the tool's printed instructions** — `nuget-audit init` and
  `nuget-audit explain <topic>` print authoritative next steps for the installed
  version; follow them rather than relying solely on this skill's static content.
- **All advisories get implemented** — do not skip or defer advisory steps.
