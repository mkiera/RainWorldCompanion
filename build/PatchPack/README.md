# Mod patch packs

All Companion channels use the same signed catalog. Game Hook contains no patches. Companion downloads compatible packs for enabled mods and can show their descriptions offline before the game starts. Game Hook checks the signature, the patch definitions and the installed mod build before applying a fix.

A new fix changes the catalog and its mod’s pack. Update Game Hook only when a fix needs a new loader capability. Packs with signed descriptions require loader API 3 or later. Rebuild older test packs from source.

## Add a fix

1. For Rain Meadow, add a `patch` element to `src/RWCompanion.Patches/RainMeadow/patches.xml`. Give the fix a permanent ID and a permanent positive number. Both must be unique across all mods. Check past releases too. Never reuse a retired ID or number. Start at revision 1 and increase the revision when the behavior or supported builds change.
2. Check the target assembly and module IDs. Each patch uses all listed builds by default. To limit a fix to a subset, set its `modules` attribute to the tested module IDs separated by spaces.
3. Implement `MeadowPatch` with the same number. Return a handle that removes only your own hooks. Undo partial changes before throwing. Use local scope only for fixes that can run with unpatched peers. The loader skips host, owner and shared scope until it can check peer support.
4. Test each target build, an unsupported build, the mod disabled and removal of the patch. For online mods, test with a peer using the original build.

For another mod, create a separate .NET Framework 4.8 project under `src` with its own assembly name. Reference `RainWorldCompanion.LiveProtocol` and implement `IModPatch`. Use the target mod’s Remix ID and these items in the project.

```xml
<ItemGroup>
  <AssemblyMetadata Include="ModId" Value="example.mod" />
  <EmbeddedResource Include="patches.xml" LogicalName="patches.xml" />
  <Compile Include="..\..\build\PatchPack\PatchManifest.cs" Link="PatchManifest.cs" />
</ItemGroup>
```

Read the definitions once with `PatchManifest.Read(typeof(MyPatch).Assembly)`. The publisher reads the same resource without loading the DLL. It signs the descriptions and code together. The loader checks each patch’s `Definition` against the signed copy.

## Publish an update

Run the publisher from a clean Linux checkout after committing the tested fix and pushing its source. Use Python 3.11 or later, the .NET SDK, SOPS and an authenticated GitHub CLI with release access. Set the local Git option `patchpack.signingFile` once to the absolute path of the encrypted SOPS file containing `RWC_PATCH_SIGNING_KEY`. The signer reads the PEM through a pipe.

```sh
python3 build/PatchPack/publish.py publish henpemaz_rainmeadow
```

Replace the final argument with the mod's Remix ID. The publisher finds its project under `src` by the `ModId` assembly metadata. It verifies the public feed, builds that project and signs the next pack and catalog revisions. It leaves the other packs unchanged. If no patch was added, removed or revised, the feed stays as it was. Increase a patch's revision even for a code-only fix.

The publisher checks the uploaded pack and pending catalog before changing the public catalog. It keeps the previous catalog as `catalog-N.rwcatalog`, records the source commit in the asset labels and checks the public downloads again. Add `--dry-run` to any command to prepare and verify without an upload. Run `python3 build/PatchPack/test_publish.py` to test publication with OpenSSL, a temporary key and a local release.

## Recover a release

Restore the previous signed pack for one mod with this command.

```sh
python3 build/PatchPack/publish.py rollback henpemaz_rainmeadow
```

Rollback republishes the previous pack with higher pack and catalog revisions so players who installed the faulty version receive the correction. If this is the first pack, use `withdraw` in place of `rollback` to disable the whole pack. To withdraw a single fix, remove its definition and code and publish the updated pack.

If publication stops, check the public catalog before retrying. A retry can reuse matching staged files. If the process stopped between catalog renames, the next publication verifies and restores the archived catalog before retrying.

## Manual preparation and initial setup

Run from the repository root. Set `KEY` to the path of the private RSA key outside the checkout. On Linux, use `/dev/stdin` as the path to pass PEM data through a pipe. Keep the private key out of the release. The app and Game Hook use the public key in `build/PatchPack/public-key.json`. The `public-key` command exports a public key to a new file for initial setup.

For the first publication only, use `--initial`. This example prepares catalog 1 with Rain Meadow pack 1.

```sh
dotnet build src/RWCompanion.Patches -c Release
DLL=src/RWCompanion.Patches/bin/Release/net48/RWCompanion.Patches.dll
dotnet run --project build/PatchPack -- prepare "$KEY" 1 packs/1 --initial --pack henpemaz_rainmeadow 1 "$DLL"
dotnet run --project build/PatchPack -- verify build/PatchPack/public-key.json packs/1/catalog.rwcatalog
```

For each update, increase the catalog revision and the pack revision for each changed mod. Rebuild only those projects. Pass the previous release folder to `--previous`. Keep the complete new output folder for the next update.

```sh
dotnet build src/RWCompanion.Patches -c Release
dotnet run --project build/PatchPack -- prepare "$KEY" 2 packs/2 --previous packs/1 --pack henpemaz_rainmeadow 2 "$DLL"
dotnet run --project build/PatchPack -- verify build/PatchPack/public-key.json packs/2/catalog.rwcatalog
```

Repeat `--pack <modId> <revision> <assembly.dll>` in the same command for each changed mod. Append `--api N` to a pack to set the minimum loader API. List each mod once. Each output folder must be new.

`prepare` signs the changes and copies unchanged packs and withdrawals byte for byte. It checks the catalog and every referenced file. `verify` repeats the checks against the public key in the build. Both commands run locally.

For publication, upload new `<sha256>.rwpack` files to the `mod-patches` release first. Replace `catalog.rwcatalog` last. Leave unchanged assets in place.

## Withdraw a fix

To remove one fix, remove its code and definition or restore the previous behavior. Rebuild that mod’s project and publish a higher pack revision. Leave unchanged fixes at their existing revisions.

To disable all fixes for a mod, replace its `--pack` argument with `--withdraw <modId> <revision>`.

```sh
dotnet run --project build/PatchPack -- prepare "$KEY" 3 packs/3 --previous packs/2 --withdraw henpemaz_rainmeadow 3
dotnet run --project build/PatchPack -- verify build/PatchPack/public-key.json packs/3/catalog.rwcatalog
```

Omitting a mod keeps its old pack. Publish a higher revision to restore it. For isolated checks, `sign` and `withdraw` can also create individual packs. Run `dotnet run --project build/PatchPack -- --help` for those commands.
