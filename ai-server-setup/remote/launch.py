"""Starts the AI server so that it can also read images from http:// addresses.

Cove streams media to the rented machine over the SSH tunnel, so AI Core hands the server
http:// addresses instead of file paths. The server opens videos and audio with PyAV, which
reads http:// itself; images go through torchvision's decode_image, which only reads files.
This wraps decode_image to download http:// images first, then runs server.py unchanged.
"""
import os
import runpy
import sys
import urllib.parse
import urllib.request

server_dir = sys.argv[1]
os.chdir(server_dir)
sys.path.insert(0, server_dir)

try:
    import torch
    import torchvision.io as tvio

    _decode_image = tvio.decode_image

    def _quote(url):
        # AI Core puts the file's path after the address as it is, so '?', '#' and spaces in a
        # file name are part of the path: encode everything after scheme://host:port.
        scheme, rest = url.split("://", 1)
        host, _, path = rest.partition("/")
        return f"{scheme}://{host}/" + urllib.parse.quote(path, safe="/:")

    def decode_image(source, *args, **kwargs):
        if isinstance(source, str) and source.startswith(("http://", "https://")):
            with urllib.request.urlopen(_quote(source), timeout=300) as response:
                data = response.read()
            source = torch.frombuffer(bytearray(data), dtype=torch.uint8)
        return _decode_image(source, *args, **kwargs)

    tvio.decode_image = decode_image
except Exception as exc:  # The server still runs; only images over http:// fail.
    print(f"[cove-ai] Could not enable images over http: {exc}", flush=True)

sys.argv = [os.path.join(server_dir, "server.py")]
runpy.run_path(sys.argv[0], run_name="__main__")
