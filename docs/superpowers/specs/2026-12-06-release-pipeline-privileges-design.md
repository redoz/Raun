# Release pipeline privileges

## Problem

One release job held `contents: write` and `id-token: write` while it ran the tests, `npm ci`, Playwright and the
package consumers. Any dependency of any of those could have published to nuget.org. CI gave `packages: write` to its
build job, and the Dependabot lock-file job ran the pull request's own actions with write scopes before review. CI and
Release were also copies of each other, and Release had lost two of CI's checks.

`main` has no branch protection and is pushed to directly. The design does not depend on pull requests.

## Design

- `verify.yml` is a reusable workflow with `contents: read`. CI and Release both call it, so they cannot drift.
- Its `pack` job builds only the packages. It runs no tests and no npm. The other jobs run the checks, and the
  package-consumption job tests the packed artifact itself.
- `pack` reports the packages' hashes as a job output. A job can replace another job's artifact in the same run, but not
  its output. Every job that uses the artifact checks it against those hashes.
- Only `publish` in `release.yml` can write or log in to nuget.org, and only `preview` in `ci.yml` can write packages.
  Both publish files and run nothing from the repository. `preview` runs only on a push to `main`.
- `dependabot-locks.yml` has three jobs: regenerate (read-only), commit (`contents: write`) and start CI
  (`actions: write`). The two that write use no actions. The commit job takes only the content of lock files the branch
  already has.
- `.github/packages.txt` is the one list of packages, in dependency order.

## Rejected

- **Publishing from the reusable workflow.** nuget.org matches the workflow file that holds the job, `job_workflow_ref`,
  against the policy, which names `release.yml`.
- **Trusting the artifact without hashes, or storing the hashes in the artifact.** A compromised test job could replace
  both.
- **`pull_request_target` for the lock files.** It takes the workflow from `main`, but it runs with full permissions next
  to pull request content, which is easy to get wrong later. Jobs without actions close the hole under `pull_request`.
- **Creating the release tag through the REST API.** GitHub can refuse to create a ref at a commit whose workflow files
  differ from the default branch, and `main` may move during a release. Pushing the tag with git is what worked before.
- **Skipping the `version` job on a tag push.** GitHub skips jobs further down when one they depend on indirectly was
  skipped. The job runs and does nothing instead.

## Limits

The package builds still run their own locked NuGet dependencies, and the actions in `publish` are trusted by commit
SHA. Anyone who can push to `main` or push a `v*` tag can still release. `docs/RELEASING.md` says how to restrict that
with the `release` environment.
