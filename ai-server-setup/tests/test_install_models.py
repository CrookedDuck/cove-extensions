"""Tests for remote/install_models.py: run with `python3 -m unittest discover -s tests -p 'test_*.py'`."""
import importlib.util
import os
import tempfile
import unittest
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location("install_models", os.path.join(HERE, "..", "remote", "install_models.py"))
install_models = importlib.util.module_from_spec(spec)
spec.loader.exec_module(install_models)


def make_zip(path, files):
    with zipfile.ZipFile(path, "w") as archive:
        for name, data in files.items():
            archive.writestr(name, data)


class InstallModelsTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = self.tmp.name
        self.uploads = os.path.join(self.root, "uploads")
        self.server = os.path.join(self.root, "server")
        os.makedirs(self.uploads)
        os.makedirs(os.path.join(self.server, "config"))

    def tearDown(self):
        self.tmp.cleanup()

    def run_install(self):
        import sys
        argv = sys.argv
        sys.argv = ["install_models.py", self.uploads, self.server]
        try:
            install_models.main()
        finally:
            sys.argv = argv

    def test_zip_with_config_and_models_at_the_top(self):
        make_zip(os.path.join(self.uploads, "free.zip"), {
            "config/models/vivid.yaml": "a: 1",
            "models/vivid.pt": "weights",
        })
        self.run_install()
        self.assertTrue(os.path.exists(os.path.join(self.server, "config", "models", "vivid.yaml")))
        self.assertTrue(os.path.exists(os.path.join(self.server, "models", "vivid.pt")))
        self.assertTrue(os.path.exists(os.path.join(self.root, ".restart")))

    def test_zip_with_one_top_folder(self):
        make_zip(os.path.join(self.uploads, "faces.zip"), {
            "face_rec/config/models/face.yaml": "a: 1",
            "face_rec/models/face.pt2": "weights",
            "face_rec/README.txt": "ignored",
            "face_rec/models/../../evil.txt": "no",
        })
        self.run_install()
        self.assertTrue(os.path.exists(os.path.join(self.server, "models", "face.pt2")))
        self.assertFalse(os.path.exists(os.path.join(self.server, "README.txt")))
        self.assertFalse(os.path.exists(os.path.join(self.root, "evil.txt")))

    def test_license_file_goes_to_models_and_is_installed_once(self):
        with open(os.path.join(self.uploads, "actions.1.2.lic"), "w") as handle:
            handle.write("license")
        self.run_install()
        self.assertTrue(os.path.exists(os.path.join(self.server, "models", "actions.1.2.lic")))
        os.remove(os.path.join(self.root, ".restart"))
        self.run_install()
        self.assertFalse(os.path.exists(os.path.join(self.root, ".restart")))


if __name__ == "__main__":
    unittest.main()
