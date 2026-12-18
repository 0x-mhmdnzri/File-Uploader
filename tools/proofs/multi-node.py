import argparse
import concurrent.futures
import hashlib
import json
import os
import subprocess
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid


def request(base, path, *, method="GET", body=None, headers=None, status=200):
    req = urllib.request.Request(base + path, data=body, headers=headers or {}, method=method)
    try:
        response = urllib.request.urlopen(req, timeout=15)
    except urllib.error.HTTPError as error:
        response = error
    with response:
        payload = response.read()
        allowed = status if isinstance(status, tuple) else (status,)
        assert response.code in allowed, (method, path, response.code, payload)
        if response.headers.get_content_type() == "application/json":
            return json.loads(payload)
        return payload


def initiate(base, total_size, chunk_size, name=None):
    form = urllib.parse.urlencode({
        "fileName": name or f"proof-{uuid.uuid4().hex}.bin",
        "totalSize": total_size,
        "chunkSize": chunk_size,
    }).encode()
    return "/api/uploads/" + request(
        base, "/api/uploads/initiate", method="POST", body=form,
        headers={"Content-Type": "application/x-www-form-urlencoded"},
    )["uploadId"]


def put(base, upload, index, payload, **kwargs):
    headers = {"Content-Type": "application/octet-stream", **kwargs.pop("headers", {})}
    return request(base, f"{upload}/chunk/{index}", method="PUT", body=payload, headers=headers, **kwargs)


def complete(base, upload, payload):
    digest = hashlib.sha256(payload).hexdigest()
    request(base, upload + "/complete", method="POST", body=json.dumps({"checksum": digest}).encode(),
            headers={"Content-Type": "application/json"}, status=(200, 202))


def poll(base, upload, expected):
    for _ in range(120):
        state = request(base, upload + "/status")["status"]
        if state == expected:
            return
        assert state in ("Pending", "Completing"), state
        time.sleep(0.25)
    raise AssertionError(f"{upload} did not reach {expected}")


def consistency(a, b):
    upload = initiate(a, 8, 4)
    request(a, upload + "/complete", method="POST", status=400)
    put(a, upload, 0, b"bad", status=400)
    put(b, upload, 0, b"bad!", headers={"X-Chunk-SHA256": "0" * 64}, status=400)
    assert request(a, upload + "/status")["receivedCount"] == 0

    gate = threading.Barrier(2, timeout=5)

    def send(base, body):
        gate.wait()
        return put(base, upload, 0, body)["idempotent"], body

    with concurrent.futures.ThreadPoolExecutor(2) as pool:
        first = pool.submit(send, a, b"AAAA")
        second = pool.submit(send, b, b"BBBB")
        writes = sorted((first.result(), second.result()))
        assert [duplicate for duplicate, _ in writes] == [False, True], writes
        expected = writes[0][1] + b"tail"
        put(b, upload, 1, b"tail")
        assert request(a, upload + "/status")["receivedCount"] == 2

        gate.reset()

        def finish(base):
            gate.wait()
            complete(base, upload, expected)

        first = pool.submit(finish, a)
        second = pool.submit(finish, b)
        first.result()
        second.result()

    poll(b, upload, "Completed")
    assert request(a, upload + "/content") == expected
    assert request(b, upload + "/content") == expected
    print("Integration passed: cross-node writes, checksum rejection, and concurrent completion")


def docker(*args):
    return subprocess.check_output(["docker", "compose", "-f", "docker-compose.multi.yml", *args], text=True).strip()


def wait_ready(base):
    for _ in range(60):
        try:
            if request(base, "/health/ready")["status"] == "Healthy":
                return
        except (OSError, AssertionError):
            time.sleep(0.5)
    raise AssertionError(f"{base} failed readiness")


def compose_proofs(gateway):
    a = "http://" + docker("port", "--index", "1", "api", "8080")
    b = "http://" + docker("port", "--index", "2", "api", "8080")
    wait_ready(a)
    wait_ready(b)
    wait_ready(gateway)
    consistency(a, b)

    replicas = {}
    for container in docker("ps", "-q", "api").splitlines():
        number = subprocess.check_output([
            "docker", "inspect", "-f", '{{ index .Config.Labels "com.docker.compose.container-number" }}', container,
        ], text=True).strip()
        replicas[number] = container

    upload = initiate(gateway, 8, 4)
    put(gateway, upload, 0, b"head")
    subprocess.run(["docker", "stop", replicas["1"]], check=True)
    try:
        # Resume at the same public address with only one API replica available.
        wait_ready(gateway)
        assert request(gateway, upload + "/status")["receivedCount"] == 1
        put(gateway, upload, 1, b"tail")
        complete(gateway, upload, b"headtail")
        poll(gateway, upload, "Completed")
        assert request(gateway, upload + "/content") == b"headtail"

        recovering = initiate(gateway, 4, 4)
        put(gateway, recovering, 0, b"live")
        upload_id = recovering.rsplit("/", 1)[1]
        checksum = hashlib.sha256(b"live").hexdigest()
        # Seed the durable state left by a crash after the CAS and before enqueue.
        # The replicas share one SQLite file on the shared volume; write to it from a throwaway
        # container on the same host (the API image ships no sqlite client).
        volume = subprocess.check_output([
            "docker", "inspect", "-f",
            '{{ range .Mounts }}{{ if eq .Destination "/data" }}{{ .Name }}{{ end }}{{ end }}',
            replicas["2"],
        ], text=True).strip()
        seed = (
            "import sqlite3, sys\n"
            "db = sqlite3.connect('/data/uploads.db', timeout=30)\n"
            "cur = db.execute('UPDATE UploadSessions SET Status = 5, Checksum = ?, Version = Version + 1 "
            "WHERE upper(Id) = upper(?) AND Status = 0', (sys.argv[1], sys.argv[2]))\n"
            "db.commit()\n"
            "sys.exit(0 if cur.rowcount == 1 else 1)\n"
        )
        image = os.environ.get("UPLOADER_DOCKERHUB_PREFIX", "") + "python:3.12-alpine"
        subprocess.run(["docker", "run", "--rm", "-v", f"{volume}:/data", image,
                        "python", "-c", seed, checksum, upload_id], check=True)
        poll(gateway, recovering, "Completed")
        assert request(gateway, recovering + "/content") == b"live"

    finally:
        subprocess.run(["docker", "start", replicas["1"]], check=True)

    wait_ready(a)
    subprocess.run(["docker", "stop", replicas["2"]], check=True)
    try:
        wait_ready(gateway)
        assert request(gateway, upload + "/content") == b"headtail"
    finally:
        subprocess.run(["docker", "start", replicas["2"]], check=True)
    print("E2E passed: upload resumed and content stayed available across API replica outages behind NGINX, and durable completion recovered")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--nodes", nargs=2)
    parser.add_argument("--gateway", default="http://127.0.0.1:5073")
    args = parser.parse_args()
    if args.nodes:
        for node in args.nodes:
            wait_ready(node)
        consistency(*args.nodes)
    else:
        compose_proofs(args.gateway)
