# Working in this repo

Start with [CONTRIBUTING.md](CONTRIBUTING.md) for setup, PR expectations, and the AI policy —
in particular, every change needs a human author who understands it and stands behind it.

## Writing documentation

Follow the [Cove documentation style guide](docs-site/src/content/docs/docs/developer/contributing/website.mdx). Apply ASD-STE100 Simplified Technical English principles. Use short, active sentences and consistent terms. Give one action per step. Keep UI labels, commands, identifiers and technical constraints exact.

For Get Started and User Guide pages, lead with a task. Show a practical example with fictional data, then tell the reader how to check the result. Prefer examples from the demo library that readers can adapt. Keep definitions and implementation details in Reference or Developer pages when possible. Edit shared topics in `docs/feature-guides/` so the website and the in-app guide stay in sync.

## The extension ABI is `Cove.Core`, `Cove.Plugins`, `Cove.Sdk`

Extensions are separately compiled DLLs that ship on their own schedule and load into the running
host. Their IL is frozen at *their* build time, so the public surface of those three projects is a
binary contract with code you are not editing and cannot recompile.

**Before changing any public signature in `src/Cove.Core`, `src/Cove.Plugins`, or `src/Cove.Sdk`,
read the Compatibility / ABI section of [src/Cove.Sdk/README.md](src/Cove.Sdk/README.md).**

The trap worth naming here, because it looks safe and the compiler will not warn you:

> **Appending a parameter to an existing method breaks every shipped extension, even with a default
> value.** Optional parameters are resolved at the call site, so an already-compiled extension holds
> a hard reference to the old arity and throws `MissingMethodException` when that call is first
> reached — often deep inside a feature, long after startup.

Keep the old signature as a forwarding default interface method (`[EditorBrowsable(Never)]`, no
default values on the shim). The README has the pattern, the other breaking shapes — records gaining
positional parameters, new abstract interface members, renames, return-type changes — and how to
verify a shim reached metadata.

The compiler will not warn you. In-repo call sites keep compiling precisely because the change is
source-compatible; only already-built extensions break. The builds of those three projects therefore
run ApiCompat against the latest stable release's packages. Treat a `CP` error as a real break to fix,
not as a suppression to generate.

## Release notes

Follow CONTRIBUTING.md for release impact. Do not edit CHANGELOG.md during development. Add required notes for security, compatibility breaks, migrations or upgrade steps. Use the prepare-release skill for release preparation.
