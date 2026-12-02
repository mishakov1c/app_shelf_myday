import importlib.util
import pathlib
import unittest

spec = importlib.util.spec_from_file_location("feed", pathlib.Path(__file__).resolve().parents[1] / "scripts" / "publish_update_feed.py")
feed = importlib.util.module_from_spec(spec)
spec.loader.exec_module(feed)
REPO = "mishakov1c/app_shelf_myday"

def release(version, preview=False, draft=False):
    name = "MyDayPlugin-" + version + ".asplugin"
    tag = "v" + version
    return {"tag_name": tag, "draft": draft, "prerelease": preview, "body": "Notes",
            "assets": [{"name": name, "size": 1234, "digest": "sha256:" + "a" * 64,
                        "browser_download_url": f"https://github.com/{REPO}/releases/download/{tag}/{name}"}]}

class UpdateFeedTests(unittest.TestCase):
    def test_first_release_and_later_release(self):
        first = release("0.1.0", True)
        second = release("0.1.1", True)
        result = feed.build_feed(REPO, [[second], [first]], "v0.1.1")
        self.assertEqual(result["schema"], 1)
        self.assertEqual(result["repository"], REPO)
        self.assertEqual([r["tag_name"] for r in result["releases"]], ["v0.1.1", "v0.1.0"])
        self.assertTrue(result["releases"][0]["prerelease"])
        self.assertEqual(result["releases"][0]["assets"][0]["digest"], second["assets"][0]["digest"])

    def test_stable_and_draft(self):
        result = feed.build_feed(REPO, [[release("0.1.2"), release("0.1.3", draft=True)]], "v0.1.2")
        self.assertEqual(len(result["releases"]), 1)
        self.assertFalse(result["releases"][0]["prerelease"])

    def test_missing_release(self):
        with self.assertRaises(ValueError):
            feed.build_feed(REPO, [[release("0.1.0")]], "v0.1.1")

    def test_invalid_asset(self):
        for key, value in [("size", 0), ("digest", None), ("browser_download_url", "https://example.com/file"), ("name", "Wrong.asplugin")]:
            item = release("0.1.1")
            item["assets"][0][key] = value
            with self.subTest(key=key), self.assertRaises(ValueError):
                feed.build_feed(REPO, [[item]], "v0.1.1")

    def test_duplicate(self):
        with self.assertRaises(ValueError):
            feed.build_feed(REPO, [[release("0.1.1"), release("0.1.1")]], "v0.1.1")

if __name__ == "__main__":
    unittest.main()
