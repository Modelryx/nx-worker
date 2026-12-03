"""Verify managed NX publication through a registered external CAD worker."""

import argparse
import hashlib
import json
import os
import time
import uuid
from pathlib import Path
from urllib.parse import urlsplit

import httpx

EXTERNAL_WORKERS = "/api/v1/admin/external-workers"
EXTERNAL_JOB_TYPE = "EXTERNAL_CAD_TO_MODELRYX"


def nx_registration(request):
    registrations = request("GET", EXTERNAL_WORKERS).json()
    candidates = [
        worker
        for worker in registrations
        if worker["enabled"]
        and worker["capabilities"]["cadSystem"] == "siemens_nx"
        and ".prt" in worker["capabilities"]["sourceExtensions"]
    ]
    if len(candidates) != 1:
        raise RuntimeError(
            "Expected exactly one enabled Siemens NX registration for .prt"
        )
    return candidates[0]


def nx_status(request, worker_id):
    statuses = request("GET", f"{EXTERNAL_WORKERS}/status").json()
    return next((worker for worker in statuses if worker["id"] == worker_id), {})


def is_nx_job(job, worker_url):
    remote = (job.get("diagnostics_json") or {}).get("remote", {})
    return (
        job["type"] == EXTERNAL_JOB_TYPE
        and remote.get("cad_system") == "siemens_nx"
        and remote.get("server") == worker_url.rstrip("/")
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server-url", required=True)
    parser.add_argument("--fixture-directory", required=True, type=Path)
    parser.add_argument("--timeout", type=int, default=600)
    args = parser.parse_args()
    worker_root = Path(__file__).resolve().parents[1]
    server_root = Path(
        os.environ.get("MODELRYX_SERVER_ROOT", worker_root.parent.parent / "Modelryx")
    )
    artifacts = worker_root / "artifacts"
    fixture = args.fixture_directory.resolve()
    if artifacts.resolve() not in fixture.parents:
        raise ValueError(
            "Use synthetic fixtures generated under the worker's artifacts directory"
        )
    spec = json.loads((fixture / "fixture.json").read_text())
    assert spec["provenance"].startswith("Generated 10x20x30 mm block;")
    files = {
        name: (fixture / name).read_bytes() for name in (spec["root"], spec["child"])
    }
    source_hashes = {
        name: hashlib.sha256(data).hexdigest() for name, data in files.items()
    }
    run_id = uuid.uuid4().hex
    evidence = artifacts / ("server-publication-" + run_id)
    evidence.mkdir()
    report = {
        "server": args.server_url,
        "fixture": str(fixture),
        "checks": [],
        "sourceHashes": source_hashes,
    }

    def save(name, data):
        (evidence / name).write_text(json.dumps(data, indent=2), encoding="utf-8")

    def check(condition, message):
        report["checks"].append({"check": message, "passed": bool(condition)})
        save("checks.json", report)
        if not condition:
            raise AssertionError(message)

    credentials = {}
    for env_file in (server_root / ".env", server_root / "server/.env"):
        if env_file.exists():
            for line in env_file.read_text(encoding="utf-8-sig").splitlines():
                key, separator, value = line.partition("=")
                if separator and key.strip() in {
                    "MODELRYX_BOOTSTRAP_ADMIN_USERNAME",
                    "MODELRYX_BOOTSTRAP_ADMIN_PASSWORD",
                }:
                    credentials[key.strip()] = value.strip().strip('"').strip("'")
    with httpx.Client(
        base_url=args.server_url.rstrip("/"), timeout=45, follow_redirects=False
    ) as client:

        def request(method, path, **kwargs):
            if (
                not path.startswith("/")
                or path.startswith("//")
                or urlsplit(path).netloc
            ):
                raise ValueError(
                    "Authenticated requests must stay on the selected server"
                )
            response = client.request(method, path, **kwargs)
            if response.is_error:
                raise RuntimeError(
                    f"{method} {path}: HTTP {response.status_code}: {response.text[:1500]}"
                )
            return response

        try:
            login = request(
                "POST",
                "/api/v1/auth/login",
                json={
                    "username": os.environ.get(
                        "MODELRYX_BOOTSTRAP_ADMIN_USERNAME",
                        credentials.get("MODELRYX_BOOTSTRAP_ADMIN_USERNAME", "admin"),
                    ),
                    "password": os.environ.get(
                        "MODELRYX_BOOTSTRAP_ADMIN_PASSWORD",
                        credentials.get("MODELRYX_BOOTSTRAP_ADMIN_PASSWORD", "admin"),
                    ),
                },
            ).json()
            client.headers["Authorization"] = "Bearer " + login["access_token"]
            del login
            worker = nx_registration(request)
            nx = nx_status(request, worker["id"])
            save("worker-status.json", nx)
            check(
                nx.get("availability") == "ONLINE"
                and {"part", "assembly"}
                <= set(nx.get("capabilities", {}).get("documentKinds", [])),
                "Registered NX worker is ready for parts and assemblies",
            )
            staged = request(
                "POST",
                "/api/v1/staging",
                json={
                    "client_staging_id": str(uuid.uuid4()),
                    "operation": "CREATE_ITEM",
                    "files": [
                        {
                            "logical_path": name,
                            "filename": name,
                            "byte_size": len(data),
                            "sha256": source_hashes[name],
                            "mime_type": "application/octet-stream",
                        }
                        for name, data in files.items()
                    ],
                },
            ).json()
            report["stagingId"] = staged["id"]
            save("checks.json", report)
            rows = {row["logical_path"]: row for row in staged["files"]}
            for name, data in files.items():
                request(
                    "PUT",
                    rows[name]["upload_url"],
                    content=data,
                    headers={"Content-Type": "application/octet-stream"},
                )
            root_file, child_file = rows[spec["root"]]["id"], rows[spec["child"]]["id"]
            revision = {
                "revision_code": "A",
                "cad_system": "Siemens NX",
                "native_format": "PRT",
            }
            root_number, child_number = "NX-QA-ASM-" + run_id, "NX-QA-PART-" + run_id
            proposal = request(
                "PUT",
                f"/api/v1/staging/{staged['id']}/proposal",
                json={
                    "expected_snapshot_version": staged["snapshot_version"],
                    "operation": "CREATE_ITEM",
                    "item": {
                        "item_number": root_number,
                        "name": "NX publication qualification assembly",
                        "item_type": "ASSEMBLY",
                    },
                    "revision": revision,
                    "artifacts": [
                        {
                            "client_artifact_id": str(uuid.uuid4()),
                            "owner_staged_file_id": None,
                            "artifact_type": "CAD_ASSEMBLY",
                            "name": "Generated qualification assembly",
                            "classification": "AUTHORITATIVE",
                            "relation_type": "SPECIFICATION",
                            "is_primary": True,
                            "files": [
                                {
                                    "staged_file_id": root_file,
                                    "reference_name": "MODEL",
                                    "role": "PRIMARY",
                                },
                                {
                                    "staged_file_id": child_file,
                                    "reference_name": spec["child"],
                                    "role": "SECONDARY",
                                },
                            ],
                        },
                        {
                            "client_artifact_id": str(uuid.uuid4()),
                            "owner_staged_file_id": child_file,
                            "artifact_type": "CAD_MODEL",
                            "name": "Generated qualification block",
                            "classification": "AUTHORITATIVE",
                            "relation_type": "SPECIFICATION",
                            "is_primary": True,
                            "files": [
                                {
                                    "staged_file_id": child_file,
                                    "reference_name": "MODEL",
                                    "role": "PRIMARY",
                                }
                            ],
                        },
                    ],
                    "identity_decisions": [
                        {"staged_file_id": root_file, "decision": "CREATE_NEW"},
                        {
                            "staged_file_id": child_file,
                            "decision": "CREATE_NEW",
                            "item": {
                                "item_number": child_number,
                                "name": "NX publication qualification block",
                                "item_type": "PART",
                            },
                            "revision": revision,
                        },
                    ],
                    "bom": [
                        {
                            "parent_staged_file_id": root_file,
                            "child_staged_file_id": child_file,
                            "instance_name": placement["name"],
                            "quantity": 1,
                            "transform": placement["transform"],
                        }
                        for placement in spec["placements"]
                    ],
                },
            ).json()
            validation = request(
                "POST", f"/api/v1/staging/{staged['id']}/validate"
            ).json()
            save("staging-validation.json", validation)
            ready = request(
                "POST",
                f"/api/v1/staging/{staged['id']}/ready",
                json={"expected_snapshot_version": proposal["snapshot_version"]},
            ).json()
            commit_payload = {
                "snapshot_version": ready["snapshot_version"],
                "commit_id": str(uuid.uuid4()),
            }
            committed = request(
                "POST", f"/api/v1/uploads/{staged['id']}/commit", json=commit_payload
            ).json()
            save("commit.json", committed)
            report.update(
                {
                    "rootItemNumber": root_number,
                    "childItemNumber": child_number,
                    "rootRevisionId": committed["revision_id"],
                }
            )
            save("checks.json", report)
            print(
                "Committed qualification Items: " + root_number + ", " + child_number,
                flush=True,
            )
            root_revision = committed["revision_id"]
            before = request("GET", f"/api/v1/revisions/{root_revision}/bom").json()
            save("bom-before.json", before)

            def bom_identity(bom):
                return sorted(
                    (
                        row["id"],
                        row["child_revision"]["id"],
                        row["occurrence_key"],
                        row["quantity"],
                        row["transform"],
                    )
                    for row in bom["occurrences"]
                )

            check(
                len(before["occurrences"]) == 2
                and len({row["child_revision"]["id"] for row in before["occurrences"]})
                == 1,
                "Two repeated placements reference one explicit managed child revision",
            )
            repeated_commit = request(
                "POST", f"/api/v1/uploads/{staged['id']}/commit", json=commit_payload
            ).json()
            check(
                repeated_commit["content_snapshot_id"]
                == committed["content_snapshot_id"]
                and repeated_commit["revision_id"] == root_revision,
                "Commit retry is idempotent",
            )
            revision_ids = {
                row["child_revision"]["id"] for row in before["occurrences"]
            } | {root_revision}
            deadline, previous = time.monotonic() + args.timeout, None
            while True:
                jobs = [
                    job
                    for revision_id in revision_ids
                    for job in request(
                        "GET", f"/api/v1/revisions/{revision_id}/processing-jobs"
                    ).json()
                ]
                save("processing-jobs.json", jobs)
                states = sorted(
                    (job["revision_id"], job["state"], job["stage"]) for job in jobs
                )
                if states != previous:
                    print("Processing: " + json.dumps(states), flush=True)
                    previous = states
                if any(job["state"] in {"FAILED", "CANCELLED"} for job in jobs):
                    raise AssertionError("Processing failed; see processing-jobs.json")
                if len(jobs) == len(revision_ids) and all(
                    job["state"] == "SUCCEEDED" for job in jobs
                ):
                    break
                if time.monotonic() >= deadline:
                    raise TimeoutError(
                        "Publication did not finish before the qualification deadline"
                    )
                time.sleep(2)
            check(
                all(is_nx_job(job, nx["url"]) for job in jobs),
                "Both native documents use NX processing",
            )
            after = request("GET", f"/api/v1/revisions/{root_revision}/bom").json()
            save("bom-after.json", after)
            check(
                bom_identity(before) == bom_identity(after),
                "Publication preserves committed child revisions, occurrence identities and transforms",
            )
            for revision_id in revision_ids:
                metadata = request(
                    "GET", f"/api/v1/revisions/{revision_id}/metadata"
                ).json()
                save(revision_id + "-metadata.json", metadata)
                check(
                    metadata["current"]["source_system"] == "siemens_nx",
                    "Published metadata retains native NX provenance",
                )
                artifacts = request(
                    "GET", f"/api/v1/item-revisions/{revision_id}/artifacts"
                ).json()
                save(revision_id + "-artifacts.json", artifacts)
                outputs = [
                    (relation["artifact"], file)
                    for relation in artifacts
                    for file in relation["artifact"]["files"]
                    if file["original_filename"] == "siemens_nx.snapshot.json"
                ]
                check(
                    len(outputs) == 1,
                    "Server publishes one native NX snapshot per document",
                )
                artifact, file = outputs[0]
                check(
                    artifact["classification"] == "DERIVED"
                    and artifact["derived_from_artifact_id"] is not None,
                    "Native snapshot keeps derived-to-authoritative lineage",
                )
                data = request("GET", file["download_url"]).content
                check(
                    len(data) == file["byte_size"]
                    and hashlib.sha256(data).hexdigest() == file["sha256"],
                    "Authenticated native snapshot download matches its stored size and SHA-256",
                )
            check(
                all(
                    hashlib.sha256((fixture / name).read_bytes()).hexdigest() == digest
                    for name, digest in source_hashes.items()
                ),
                "Local generated CAD sources retain their hashes",
            )
            report["passed"] = True
        except Exception as error:
            report["passed"] = False
            report["error"] = str(error)
            raise
        finally:
            save("checks.json", report)
            print("Evidence: " + str(evidence), flush=True)
    print(
        "PASS: live server-to-NX publication and managed BOM qualification", flush=True
    )


if __name__ == "__main__":
    main()
