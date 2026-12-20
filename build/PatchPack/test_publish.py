import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import publish as pub


class LocalRelease:
    def __init__(self, initial):
        self.files = {}
        self.operations = []
        self.fail = False
        for path in initial.iterdir():
            self.upload(path, "")
        self.operations.clear()

    def assets(self):
        return {name: dict(name=name, id=index, digest="sha256:" + pub.digest(data), label=label)
                for name, (index, data, label) in self.files.items()}

    def upload(self, path, label):
        if path.name in self.files:
            raise FileExistsError(path.name)
        self.operations.append(path.name)
        self.files[path.name] = (len(self.files), path.read_bytes(), label)

    def rename(self, asset, name):
        if self.fail and name == pub.CATALOG and asset["name"].endswith(".pending"):
            self.fail = False
            raise OSError("interrupted")
        if name in self.files:
            raise FileExistsError(name)
        self.operations.append(name)
        old = next(key for key, item in self.files.items() if item[0] == asset["id"])
        self.files[name] = self.files.pop(old)

    def download(self, name):
        return self.files[name][1]


MOD = "henpemaz_rainmeadow"


class Publication(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        os.environ.setdefault("DOTNET_ROLL_FORWARD", "Major")
        scratch = pub.ROOT / ".tmp"
        scratch.mkdir(exist_ok=True)
        tmp = tempfile.TemporaryDirectory(dir=scratch)
        cls.addClassCleanup(tmp.cleanup)
        cls.root = Path(tmp.name)
        pub.build(pub.PROJECT)
        cls.dll = pub.assembly_for(MOD)
        cls.key = subprocess.check_output(["openssl", "genpkey", "-algorithm", "RSA", "-quiet"])
        public = cls.root / "key.json"
        pub.tool("public-key", "/dev/stdin", public, key=cls.key)
        cls.enterClassContext(patch.object(pub, "KEY", public))
        cls.enterClassContext(patch.object(pub, "assembly_for", return_value=cls.dll))
        cls.initial = cls.root / "initial"
        pub.tool("prepare", "/dev/stdin", "1", cls.initial, "--initial", "--withdraw", "other", "7",
                 "--withdraw", MOD, "4", key=cls.key)

    def setUp(self):
        self.release = LocalRelease(self.initial)

    def prepare(self, action):
        tmp = tempfile.TemporaryDirectory(dir=self.root)
        self.addCleanup(tmp.cleanup)
        work = Path(tmp.name)
        assets = self.release.assets()
        result = pub.prepare(self.release, assets, work, action, MOD, lambda: self.key)
        if result:
            return self.release, assets, work, *result, "a" * 40, action

    def current(self):
        catalog = json.loads(self.release.download(pub.CATALOG))
        entries = {x["ModId"]: x for x in catalog["Entries"]}
        self.assertEqual(7, entries["other"]["Revision"])
        self.assertEqual((self.initial / (entries["other"]["Sha256"] + ".rwpack")).read_bytes(),
                         self.release.download(entries["other"]["Sha256"] + ".rwpack"))
        pack = json.loads(self.release.download(entries[MOD]["Sha256"] + ".rwpack"))
        return catalog["Revision"], pack["Revision"], pack["Assembly"]

    def test_update_withdraw_and_rollback(self):
        pub.promote(*self.prepare("publish"))
        self.assertTrue(self.release.operations[0].endswith(".rwpack"))
        self.assertEqual(pub.CATALOG, self.release.operations[-1])
        catalog, revision, dll = self.current()
        self.assertEqual((2, 5), (catalog, revision))
        self.assertTrue(dll)
        self.assertIsNone(self.prepare("publish"))
        pub.promote(*self.prepare("withdraw"))
        self.assertEqual((3, 6, ""), self.current())
        pub.promote(*self.prepare("rollback"))
        self.assertEqual((4, 7, dll), self.current())

    def test_interrupted_swap_restores_catalog_and_retry_reuses_pack(self):
        args = self.prepare("publish")
        self.release.fail = True
        with self.assertRaisesRegex(OSError, "interrupted"):
            pub.promote(*args)
        self.assertEqual((1, 4, ""), self.current())
        pub.promote(*self.prepare("publish"))
        self.assertEqual(1, sum(name.endswith(".rwpack") for name in self.release.operations))
        self.assertEqual((2, 5), self.current()[:2])

    def test_restart_after_process_exit_between_renames(self):
        release, assets, work, number, pack, *_ = self.prepare("publish")
        release.upload(pack, "pack")
        pending = work / f"catalog-{number}.pending"
        pending.write_bytes((work / "next" / pub.CATALOG).read_bytes())
        release.upload(pending, "catalog")
        release.rename(assets[pub.CATALOG], "catalog-1.rwcatalog")
        recovered = pub.recover(release, release.assets(), work)
        self.assertEqual(assets[pub.CATALOG], recovered[pub.CATALOG])
        pub.promote(*self.prepare("publish"))
        self.assertEqual((2, 5), self.current()[:2])

    def test_stale_writer_cannot_replace_newer_feed(self):
        args = self.prepare("publish")
        self.release.rename(args[1][pub.CATALOG], "moved")
        self.release.upload(self.initial / pub.CATALOG, "concurrent")
        with self.assertRaisesRegex(ValueError, "Feed changed"):
            pub.promote(*args)
        self.assertEqual((1, 4, ""), self.current())

    def test_untrusted_feed_never_reaches_signing(self):
        data = json.loads(self.release.download(pub.CATALOG))
        data["Revision"] += 1
        self.release.files[pub.CATALOG] = (99, json.dumps(data).encode(), "")
        with self.assertRaises(subprocess.CalledProcessError):
            self.prepare("publish")
        self.assertEqual([], self.release.operations)


if __name__ == "__main__":
    unittest.main()
