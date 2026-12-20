# Mod patch packs

All Companion channels use one signed catalog. Each entry names one mod and one signed pack. Companion downloads a pack only when the mod is enabled, the loader supports it and the revision is newer. A player can pin an older pack. Game Hook checks the target assembly and module ID before applying a fix.

## Add a fix

1. Add an `IModPatch` to the target mod’s project. For Rain Meadow, add a row in `MeadowDefinitions.cs` and implement `MeadowPatch` with the same number. Give the patch a permanent ID, an unused positive number and revision 1. Increase the patch revision when its behavior or supported builds change.
2. List the module IDs you tested. Return a handle that removes only your own hooks. Clean up any partial change before throwing from `Apply`.
3. Use local scope only for fixes that can run with unpatched peers. The loader skips host, owner and shared scope until it can check peer support.
4. Test each target build, an unsupported build, the mod disabled and removal of the patch. For online mods, test with a peer using the original build.

`src/RWCompanion.Patches` contains only Rain Meadow fixes. Game Hook 1.2.0 bundles revision 2 of that pack. It supports loader API 2, which can apply patches before mods initialize. The missing cape list fix needs this capability. For another mod, create a separate .NET Framework 4.8 project alongside it with its own assembly name. Reference `RainWorldCompanion.LiveProtocol`. Set the mod ID in each patch definition and in an `ItemGroup` in the project. Replace the example value with the target mod’s Remix ID.

```xml
<AssemblyMetadata Include="ModId" Value="henpemaz_rainmeadow" />
```

The publisher checks the assembly metadata without running the DLL. Game Hook checks individual patch definitions when it loads the pack.

## Prepare the first release

Run from the repository root. Set `KEY` to the path of the private RSA signing key outside the checkout. Export its public key once before building the app and hook. Without that public key, Game Hook uses only the bundled pack.

```sh
dotnet run --project build/PatchPack -- public-key "$KEY" build/PatchPack/public-key.json
```

Build the changed projects. This example prepares catalog 1 with Rain Meadow pack 3, one revision above the bundled copy. Use `--initial` only for the first release.

```sh
dotnet build src/RWCompanion.Patches -c Release
DLL=src/RWCompanion.Patches/bin/Release/net48/RWCompanion.Patches.dll
dotnet run --project build/PatchPack -- prepare "$KEY" 1 packs/1 --initial --pack henpemaz_rainmeadow 3 "$DLL"
```

## Update a release

Increase the catalog revision for each publication and the pack revision for each changed mod. Rebuild only those projects. Pass the last release folder to `--previous`. The publisher copies unchanged packs, including withdrawals, byte for byte. Keep the complete output folder for the next update.

```sh
dotnet run --project build/PatchPack -- prepare "$KEY" 2 packs/2 --previous packs/1 --pack henpemaz_rainmeadow 4 "$DLL"
dotnet run --project build/PatchPack -- verify build/PatchPack/public-key.json packs/2/catalog.rwcatalog
```

Repeat `--pack <modId> <revision> <assembly.dll>` for each changed mod in the same command. Append `--api N` to a pack to override the current loader API requirement. List each mod once. Each output folder must be new.

`prepare` signs the changed packs and catalog and verifies every referenced file. `verify` repeats the checks against the public key in the build. Both commands run locally. For publication, upload new `<sha256>.rwpack` files to the `mod-patches` release first. Replace `catalog.rwcatalog` last. Leave unchanged assets in place.

## Withdraw a fix

For one fix, remove it or restore its previous behavior, rebuild that mod’s project and publish a higher pack revision. Keep the other fixes at their existing revisions.

To disable all fixes for one mod, replace its `--pack` argument with `--withdraw <modId> <revision>`. This example signs a withdrawal that also suppresses the bundled Rain Meadow fixes.

```sh
dotnet run --project build/PatchPack -- prepare "$KEY" 3 packs/3 --previous packs/2 --withdraw henpemaz_rainmeadow 5
```

Omitting a mod keeps its old pack. Publish a higher revision to restore it. For isolated checks, `sign` and `withdraw` can also create individual packs. Run `dotnet run --project build/PatchPack -- --help` for those commands.
