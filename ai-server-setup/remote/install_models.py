"""Copies the model files uploaded from Cove into the AI server folder.

Model downloads are zips holding a ``config`` and a ``models`` folder, sometimes inside one top
folder. Those two folders are merged into the server folder. License files (``.lic``) and loose
model files go into ``models``. A file is installed once; ``.installed`` lists what was done.
"""
import os
import shutil
import sys
import zipfile

KNOWN = ("config", "models")


def zip_prefix(names):
    """The folder inside the zip that holds config/ and models/ ('' when they are at the top)."""
    for name in names:
        parts = name.replace("\\", "/").split("/")
        for i, part in enumerate(parts[:-1]):
            if part in KNOWN:
                return "/".join(parts[:i])
    return None


def install_zip(path, server):
    with zipfile.ZipFile(path) as archive:
        names = [n for n in archive.namelist() if not n.endswith("/")]
        prefix = zip_prefix(names)
        if prefix is None:
            # No config/models folders: treat every file as a model file.
            target = os.path.join(server, "models")
            os.makedirs(target, exist_ok=True)
            for name in names:
                dest = os.path.join(target, os.path.basename(name))
                with archive.open(name) as src, open(dest, "wb") as out:
                    shutil.copyfileobj(src, out)
            return len(names)
        count = 0
        for name in names:
            rel = name.replace("\\", "/")
            if prefix:
                if not rel.startswith(prefix + "/"):
                    continue
                rel = rel[len(prefix) + 1:]
            if rel.split("/")[0] not in KNOWN or ".." in rel.split("/"):
                continue
            dest = os.path.join(server, *rel.split("/"))
            os.makedirs(os.path.dirname(dest), exist_ok=True)
            with archive.open(name) as src, open(dest, "wb") as out:
                shutil.copyfileobj(src, out)
            count += 1
        return count


def main():
    uploads, server = sys.argv[1], sys.argv[2]
    done_path = os.path.join(uploads, ".installed")
    done = set()
    if os.path.exists(done_path):
        with open(done_path, encoding="utf-8") as handle:
            done = {line.strip() for line in handle if line.strip()}
    files = sorted(f for f in os.listdir(uploads) if not f.startswith("."))
    if not files:
        print("No model files were uploaded. Add them under Model files and run the setup again.")
        return
    changed = False
    for name in files:
        path = os.path.join(uploads, name)
        key = f"{name}:{os.path.getsize(path)}"
        if key in done:
            print(f"{name}: already installed")
            continue
        if name.lower().endswith(".zip"):
            count = install_zip(path, server)
            print(f"{name}: installed {count} files")
        else:
            os.makedirs(os.path.join(server, "models"), exist_ok=True)
            shutil.copyfile(path, os.path.join(server, "models", name))
            print(f"{name}: copied to models")
        done.add(key)
        changed = True
    with open(done_path, "w", encoding="utf-8") as handle:
        handle.write("\n".join(sorted(done)) + "\n")
    if changed:
        open(os.path.join(os.path.dirname(uploads), ".restart"), "w").close()


if __name__ == "__main__":
    main()
