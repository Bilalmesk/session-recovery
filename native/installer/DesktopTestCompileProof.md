# Desktop Test hosted compile proof

This is the compile and pack gate for the private Desktop Test, not the
Preview or the stable installer. The workflow does not install or launch
the candidate, upload any EXE, or publish a release. GitHub permits
signed-in repository readers to download [Actions artifacts](https://docs.github.com/en/actions/how-tos/manage-workflow-runs/download-workflow-artifacts).
A binary uploaded by this public repository would not be a private handoff.

After separate source review and authorization, run **Desktop Test compile
proof (no installer download)**. GitHub registers this manual workflow
only after integration on the default `main` branch. It is not pre-merge proof.
Supply both the complete reviewed main commit and its exact Git tree.
The workflow does not run on pushes or PRs. The script refuses any other
source, repo, workflow event, non-disposable runner or unclean checkout.
It does not run on an owner's personal PC.

The x64 Windows hosted job uses pinned checkout/setup actions, an isolated
SDK (`.NET 10.0.405`), lock-file restore, exact staging Python, and the
runner's x64 Visual Studio MSBuild to compile WinUI XAML. The stable
`windows-2025` label can change the image it serves. The job records the
actual image and refuses to restore/build unless both the installed Visual
Studio instance and its actual x64 MSBuild report 18.x, and MSBuild
resolves SDK 10.0.405. It does not fall back to 17.x or assume a future
major is supported. Microsoft documents an 18.0 floor for this target and
best-effort pairing of the 10.0.4xx feature band with Visual Studio 18.12.
Actual WinUI compatibility still depends on the Windows job. The candidate must have its exact source revision in the
compiled Desktop Test assembly version resource. The stager checks the
real published app's distinct identity and resources before sealing the
exact payload inventory. An official Inno 7.1.1 archive is SHA-256 pinned.

Before the only successful compile, the job changes one file in the
temporary staged copy. The compiler must reject that exact file with
the expected hash-mismatch reason and no executable. The script restores
the original bytes, rechecks the entire staged inventory and compiles
the verified input. Both candidates and build workspaces are disposable.

A successful job prints a single `SR_DESKTOP_TEST_COMPILE_RECEIPT` JSON
line with the reviewed Git identities, actual image and tool versions,
and tool, inventory and installer hashes. Verify it only alongside the
official GitHub run, attempt and job it names. It is a fingerprint of the
actual hosted output, not a standalone attestation, signature or promise
of a byte-reproducible installer. An empty or skipped job is
not a proof. The actual binary stays in the hosted worker's temporary
storage; the job has no upload, release, tag, signing or WinGet path.

## Still required

Use a separately approved **private**, disposable Windows build and
transfer environment to produce and retain an exact candidate for handoff.
Verify its own source, inventory and installer SHA-256; don't assume
a different run has identical bytes. Before sharing that EXE, use the
[Desktop Test Setup lifecycle gates](DesktopTestSetup.md) to prove exact
installed bytes, unchecked/checked Finish, silent behavior, cancellation
and guarded uninstall in a genuine standard-user environment. A normal
GitHub-hosted Windows runner is not assumed to meet that requirement.
The compile receipt marks all those cases **not run**.

The owner's actual Windows 10 recovery test remains separate. It is not
replaced by fixture data, compilation, installed launch, or clipboard
tests. Await the owner's sign-off before any public release.

Local portable review (does not run the hosted gate):

~~~sh
python -m unittest discover -s native/installer -v
~~~

References: [Microsoft SDK and MSBuild compatibility matrix](https://learn.microsoft.com/dotnet/core/porting/versioning-sdk-msbuild-vs),
[the stable label migration](https://github.com/actions/runner-images/issues/14017),
[the VS-version-specific label deprecation](https://github.com/actions/runner-images/issues/15373),
[manual dispatch from the default branch](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#workflow_dispatch).
