# Mod patch packs

Companion checks one pack for all app channels and all target mods. The hook applies fixes only to enabled mods with a matching assembly and module ID. A fix takes effect when the game next loads the hook. An offline launch can use the last confirmed pack.

## Add a fix

1. Add an `IModPatch` under `src/RWCompanion.Patches/<mod>`. Give it a stable ID, an unused positive number and revision 1. Keep the ID and number when you update the fix. Increase its revision when its behavior or supported builds change.
2. List only module IDs you tested. Return a handle that removes only your own hooks. Clean up any partial change before throwing from `Apply`.
3. Use local scope only for fixes that can run with unpatched peers. The loader skips host, owner and shared scope until it can check peer support.
4. Test each target build, an unsupported build, the mod disabled and removal of the patch. For online mods, test with a peer using the original build.
5. Build the entire pack. Increase its revision once per publication. Change the hook version when the loader or its capabilities change.

## Prepare a pack

Run from the repository root. Keep the signing key outside the checkout. Before building a hook and app that accept downloads, export the matching public key once.

```sh
dotnet run --project build/PatchPack -- public-key "$KEY" build/PatchPack/public-key.json
```

Without that public key the hook uses only its bundled pack. The bundled baseline is revision 1. Use a higher revision for the first download. The publisher creates new files and refuses to overwrite existing ones.

```sh
dotnet build src/RWCompanion.Patches -c Release
dotnet run --project build/PatchPack -- sign "$KEY" 2 current.rwpack
dotnet run --project build/PatchPack -- verify build/PatchPack/public-key.json current.rwpack
```

The download path is the asset `current.rwpack` on the `mod-patches` release. These commands only prepare local files.

## Withdraw a fix

Remove the affected patch from the source or restore its previous behavior. Rebuild and sign the whole pack with a higher pack revision. Never reuse an old pack revision. Keep the other fixes at their existing revisions.

If no fixes should run, sign a withdrawal with the next revision. For example, after pack 2, use a new output directory and run the following command.

```sh
dotnet run --project build/PatchPack -- withdraw "$KEY" 3 withdrawal.rwpack
```

Verify the file and use it as the next `current.rwpack`. It also suppresses the bundled fixes. A later signed pack with a higher revision can restore them.
