> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# SoEx.Workflow.Runtime.Elsa

This package is the Elsa runtime adapter. It holds the native termination hook
(`GovernedTerminationActivity`) and the portable flow (`WorkflowDriverActivity`, `ElsaWorkflowHost`, and
`ElsaTestWorkflowHost`). See [Packages](../../docs/reference/packages.md) and
[Run the portable flow](../../docs/how-to/run-the-portable-flow.md).

> [!WARNING]
> Before you use this package, you must decide how you get the three json-everything packages that Elsa
> needs. Their binaries on nuget.org come with a maintenance fee agreement. Each option below needs an
> action in your project. If you do nothing and your feeds do not have the `.1001` builds, restore gives
> three `NU1603` warnings and uses the next nuget.org versions of all three packages (for example
> `JsonSchema.Net` 9.4.1). These binaries come with the agreement. If your feeds have the `.1001` builds,
> restore uses them, but it also downloads the nuget.org `JsonSchema.Net` 9.4.0 binary, because Elsa
> references it. See [The json-everything packages](#the-json-everything-packages).

## The json-everything packages

Elsa 3.8 and later depend on three packages from the json-everything project: `JsonSchema.Net`,
`JsonPointer.Net`, and `Json.More.Net`. The source of these packages has the MIT license. Their binary
packages on nuget.org come with the Open Source Maintenance Fee agreement (`OSMFEULA.txt` in each
package). Under this agreement, a user with an annual gross revenue of US$10,000 or more who uses the
binaries in revenue-generating activities is asked to pay a monthly maintenance fee. The agreement does
not apply to binaries that you compile yourself.

The [Open Source Maintenance Fee website](https://opensourcemaintenancefee.org/consumers/which/) says
that the fee applies only to direct dependencies, and not to transitive dependencies. The agreement text
in `OSMFEULA.txt` does not contain this exception. It says:

> By accessing or using the Binary Release, User agrees to be bound by the terms of this Agreement.

This adapter does not reference the nuget.org binaries. It references builds of the same source that
[`eng/json-everything/build.sh`](../../eng/json-everything/build.sh) makes:

| Package | nuget.org version | Version that this adapter references |
|---|---|---|
| `JsonSchema.Net` | 9.4.0 | 9.4.0.1001 |
| `JsonPointer.Net` | 7.0.2 | 7.0.2.1001 |
| `Json.More.Net` | 3.0.1 | 3.0.1.1001 |

These builds have the MIT license only. Their assembly names, assembly versions, and strong-name key are
the same as those of the nuget.org packages, so Elsa loads them without a change.

We did this so that a reference to this adapter does not put an obligation on you that you do not know
about. It is not a judgement of the json-everything project or of its agreement. The decision is yours.
Use one of the two options below. This repository uses option 1.

### Option 1: Build the packages from source

1. Run `eng/json-everything/build.sh` one time in your clone. It puts the three packages in
   `eng/local-feed`.
2. If you consume this adapter as a package, push the three `.nupkg` files to the feed that serves the
   adapter.
3. In each project that references this adapter, reference the three packages directly at the `.1001`
   versions:

   ```xml
   <PackageReference Include="JsonSchema.Net" Version="9.4.0.1001" />
   <PackageReference Include="JsonPointer.Net" Version="7.0.2.1001" />
   <PackageReference Include="Json.More.Net" Version="3.0.1.1001" />
   ```

   If you use central package management, set the same versions with `PackageVersion` items.

Step 3 is necessary. Elsa references `JsonSchema.Net` 9.4.0. Without the direct references, restore
uses the `.1001` builds, but it also downloads the nuget.org 9.4.0 binary to your package cache. With
the direct references, restore downloads only the `.1001` builds.

### Option 2: Accept the agreement and use the nuget.org packages

Reference the three packages directly in your project, at a nuget.org version that is higher than the
`.1001` version:

```xml
<PackageReference Include="JsonSchema.Net" Version="9.4.1" />
<PackageReference Include="JsonPointer.Net" Version="7.0.3" />
<PackageReference Include="Json.More.Net" Version="3.1.0" />
```

If you use central package management, set the same versions with `PackageVersion` items. A direct
reference has priority over the dependency of the adapter. Thus your project restores the nuget.org
packages, and you do not need the local feed.

Do not use 9.4.0, 7.0.2, or 3.0.1. These versions are lower than the `.1001` versions, so restore fails
with `NU1605` (package downgrade).

When you use the nuget.org packages, the agreement applies to your use of them. Read `OSMFEULA.txt` in
each package.

To build this repository against the nuget.org packages, make the same change at the root:

1. In `Directory.Packages.props`, set the three versions to the nuget.org versions above.
2. In `nuget.config`, remove the `local-feed` source and its `packageSource` mapping.
