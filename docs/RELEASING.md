# Releasing Shofli

Releases start from a tag and publish to nuget.org with **Trusted Publishing**: the workflow trades a
short-lived GitHub OIDC token for a NuGet API key that lasts one hour, so there's no long-lived key to
store or rotate.

## One-time setup

### On nuget.org

1. Sign in, open your user menu, and choose **Trusted Publishing**.
2. Add a policy:
   - **Repository Owner:** `MoaidHathot`
   - **Repository:** `Shofli`
   - **Workflow File:** `release.yml` (the file name only, without `.github/workflows/`)
   - **Environment:** `nuget.org`. This is optional; it limits the policy to the workflow's
     `nuget.org` environment.
   - **Scopes:** allow pushing new packages *and* new versions. In **Glob Patterns and Packages**,
     enter both patterns on separate lines:

     ```text
     Shofli*
     tldw*
     ```

   If you already have the Shofli policy, edit that policy to add the second line. The same
   `release.yml` workflow and `nuget.org` environment publish both commands. Each pattern covers
   a tool pointer and six runtime-specific packages.

### On GitHub

1. Under **Settings > Secrets and variables > Actions > Variables**, add a repository variable named
   `NUGET_USER` with your nuget.org profile name (not your email address).
2. Under **Settings > Environments**, create `nuget.org`. Add yourself as a required reviewer if you
   want to approve each publish. If you skip this step, the first release creates the environment
   without protection rules.

## Cutting a release

1. Set `<VersionPrefix>` in `src/Shofli/Shofli.csproj`, for example to `0.2.0`.
2. Add a `## [0.2.0]` section to `CHANGELOG.md`. It becomes the release notes.
3. Optionally, try the packages locally first:

   ```
   ./tools/pack.ps1
   ./tools/smoke-test.ps1 -Version <the version pack.ps1 printed>
   ```

4. Commit, then tag and push:

   ```
   git tag v0.2.0
   git push origin main v0.2.0
   ```

   A tag like `v0.2.0-beta.1` publishes a prerelease. `VersionPrefix` stays `0.2.0`.

## What the workflow does

[`.github/workflows/release.yml`](../.github/workflows/release.yml) runs these jobs:

1. **validate:** the tag must be `v<VersionPrefix>`, optionally followed by `-<prerelease>`. The
   repository must be MoaidHathot/Shofli, checked by its immutable ID, so forks never publish.
2. **test:** runs the [CI workflow](../.github/workflows/ci.yml): the tests on Windows, Linux and
   macOS, plus a packaging smoke test on each.
3. **pack:** `tools/pack.ps1 -All` builds Shofli once. `tools/pack-tldw.ps1` derives the `tldw`
   packages from those unsigned artifacts, preserving the executable and Copilot runtimes.
4. **verify:** runs `tools/smoke-test.ps1` for both commands on Windows x64, Linux x64 and macOS
   Arm64. It also checks that installing `tldw` creates its own command. No Copilot sign-in is needed.
5. **publish:** uses one `NuGet/login` in the `nuget.org` environment. The twelve platform packages
   go first, followed by `Shofli` and `tldw`. Pushes use `--skip-duplicate` to support retries.
6. **release:** creates the GitHub release from the changelog section, with install instructions.

## Publishing TL;DW

Every new release tag publishes both names. To add just `tldw` to an existing release, dispatch
**Release** on `main` with the **run ID** of a successful tag release while its `packages` artifact
is available. This checks the original workflow, repository, tag and commit, then packages, verifies
and publishes only `tldw`. It does not recreate the GitHub release. If the environment restricts
deployment branches, `main` must be allowed for this manual operation. Example for `v0.4.1`:

```sh
gh workflow run release.yml --ref main -f release_run_id=50052158352
```

Local check after `./tools/pack.ps1` (use the same version it printed):

```powershell
./tools/pack-tldw.ps1 -Version <version>
./tools/smoke-test.ps1 -Version <version> -Package tldw -Source artifacts/tldw
```

Only the verified pre-Masrah tag builds listed in `tools/snapshot-contract.ps1` used
style resets and CRLF for monochrome snapshots. On a backfill, the workflow passes the
verified source commit to the tldw smoke test. Both the pointer and every platform
package must match that commit. Only those historical version/commit pairs accept
the old text styles and CRLF. New builds and backfills of migrated releases require
escape-free UTF-8 with LF, even if the version resembles an old release.

For a **local** replay of the documented `v0.4.1` release, after verifying the run
and its tag as above, use the original unsigned artifact (no publishing step):

```powershell
$commit = '97617af01030fdb431b4a28e5f1a849bc9a19a9c'
gh run download 50052158352 -n packages -D artifacts/original
./tools/pack-tldw.ps1 -Version 0.4.1 -Source artifacts/original -ExpectedCommit $commit -All
./tools/smoke-test.ps1 -Version 0.4.1 -Package tldw -Source artifacts/tldw -BackfillCommit $commit -Full
```

## Troubleshooting

- **nuget.org rejects the key or the push (401 or 403):** the policy doesn't match the run. Check the
  owner, the repository, the workflow file name, the environment, and that the scope allows new
  packages for both `Shofli*` and `tldw*`, one pattern per line.
- **"NUGET_USER is not set":** add the repository variable described above.
- **`dnx Shofli` can't find the new version yet:** nuget.org validates and indexes new packages, which
  takes a few minutes.
- **A platform fails in verify:** the job log shows that platform's doctor checks, including why the
  Copilot runtime didn't start.
