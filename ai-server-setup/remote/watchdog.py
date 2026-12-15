"""Stops this vast.ai machine when Cove has been gone for a while.

Cove keeps an SSH connection open while it uses the machine, and stops it itself when the AI
server is idle. When Cove is shut down, loses its network, or crashes, nothing would stop the
rental, so this runs on the machine: once no SSH connection has been open for the given number
of minutes, it asks vast.ai to stop (or destroy) this instance with the instance's own API key.
"""
import json
import os
import sys
import time
import urllib.request

minutes = float(sys.argv[1])
action = sys.argv[2] if len(sys.argv) > 2 else "stop"


def ssh_connections():
    count = 0
    for table in ("/proc/net/tcp", "/proc/net/tcp6"):
        try:
            with open(table, encoding="ascii") as handle:
                next(handle)
                for line in handle:
                    fields = line.split()
                    local_port = int(fields[1].rsplit(":", 1)[1], 16)
                    if local_port == 22 and fields[3] == "01":
                        count += 1
        except OSError:
            pass
    return count


def container_env():
    """vast.ai sets CONTAINER_ID and CONTAINER_API_KEY for the container's first process; SSH sessions,
    which started this script, may not have them, so read them from that process or /etc/environment too."""
    values = {}
    try:
        with open("/proc/1/environ", "rb") as handle:
            for item in handle.read().split(b"\0"):
                name, _, value = item.decode("utf-8", "replace").partition("=")
                values[name] = value
    except OSError:
        pass
    try:
        with open("/etc/environment", encoding="utf-8") as handle:
            for line in handle:
                name, _, value = line.strip().partition("=")
                values.setdefault(name, value.strip('"'))
    except OSError:
        pass
    values.update({k: v for k, v in os.environ.items() if v})
    return values


def stop_instance():
    env = container_env()
    instance = env.get("CONTAINER_ID") or env.get("VAST_CONTAINERLABEL", "").replace("C.", "")
    key = env.get("CONTAINER_API_KEY")
    if not instance or not key:
        print("No CONTAINER_ID/CONTAINER_API_KEY; cannot stop this instance.", flush=True)
        return False
    url = f"https://console.vast.ai/api/v0/instances/{instance}/"
    if action == "destroy":
        request = urllib.request.Request(url, method="DELETE", data=b"{}")
    else:
        request = urllib.request.Request(url, method="PUT", data=json.dumps({"state": "stopped"}).encode())
    request.add_header("Authorization", f"Bearer {key}")
    request.add_header("Content-Type", "application/json")
    with urllib.request.urlopen(request, timeout=60) as response:
        print(f"Asked vast.ai to {action} instance {instance}: {response.status}", flush=True)
    return True


def main():
    last_seen = time.time()
    while True:
        time.sleep(30)
        if ssh_connections() > 0:
            last_seen = time.time()
            continue
        if time.time() - last_seen >= minutes * 60:
            print(f"No connection from Cove for {minutes:g} minutes.", flush=True)
            try:
                if stop_instance():
                    return
            except Exception as exc:
                print(f"Stopping failed: {exc}", flush=True)
            last_seen = time.time()


if __name__ == "__main__":
    main()
