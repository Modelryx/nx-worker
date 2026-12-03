"""Verify NX drawing publication on deployments with the dedicated NX worker settings API."""

import argparse
import hashlib
import io
import json
import os
import time
import uuid
from pathlib import Path
from urllib.parse import urlsplit

import httpx
from pypdf import PdfReader
from verify_server_publication import NX_JOB_TYPES, NX_PUBLICATION_JOB_TYPES


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server-url", required=True)
    parser.add_argument("--fixture-directory", required=True, type=Path)
    parser.add_argument("--timeout", type=int, default=600)
    parser.add_argument(
        "--temporary-worker-url",
        help="Operator-approved temporary server-wide NX target; restored after qualification",
    )
    args = parser.parse_args()
    worker_root = Path(__file__).resolve().parents[1]
    server_root = Path(
        os.environ.get("MODELRYX_SERVER_ROOT", worker_root.parent.parent / "Modelryx")
    )
    artifacts = worker_root / "artifacts"
    fixture = args.fixture_directory.resolve()
    if artifacts.resolve() not in fixture.parents:
        raise ValueError("Use generated drawing fixtures under the worker's artifacts directory")
    expected = json.loads((fixture / "expected.json").read_text())
    if (
        expected["provenance"]
        != "Generated drawing/PMI qualification geometry; no user CAD inputs"
    ):
        raise ValueError("Unexpected fixture provenance")
    settings = {}
    for path in (server_root / ".env", server_root / "server/.env"):
        if path.exists():
            for line in path.read_text(encoding="utf-8-sig").splitlines():
                key, separator, value = line.partition("=")
                if separator and key.strip() in {
                    "MODELRYX_BOOTSTRAP_ADMIN_USERNAME",
                    "MODELRYX_BOOTSTRAP_ADMIN_PASSWORD",
                }:
                    settings[key.strip()] = value.strip().strip('"').strip("'")
    run_id = uuid.uuid4().hex
    evidence = artifacts / ("server-drawing-" + run_id)
    evidence.mkdir()
    report = {"server": args.server_url, "checks": [], "items": []}

    def save(name, data):
        (evidence / name).write_text(json.dumps(data, indent=2), encoding="utf-8")

    def check(condition, message):
        report["checks"].append({"check": message, "passed": bool(condition)})
        save("checks.json", report)
        if not condition:
            raise AssertionError(message)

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

        original_workers = None
        temporary_active = False
        try:
            login = request(
                "POST",
                "/api/v1/auth/login",
                json={
                    "username": os.environ.get(
                        "MODELRYX_BOOTSTRAP_ADMIN_USERNAME",
                        settings.get("MODELRYX_BOOTSTRAP_ADMIN_USERNAME", "admin"),
                    ),
                    "password": os.environ.get(
                        "MODELRYX_BOOTSTRAP_ADMIN_PASSWORD",
                        settings.get("MODELRYX_BOOTSTRAP_ADMIN_PASSWORD", "admin"),
                    ),
                },
            ).json()
            client.headers["Authorization"] = "Bearer " + login["access_token"]
            del login
            if args.temporary_worker_url:
                target = urlsplit(args.temporary_worker_url)
                if (
                    target.scheme not in {"http", "https"}
                    or not target.hostname
                    or target.username
                    or target.password
                ):
                    raise ValueError(
                        "Temporary worker requires a credential-free HTTP URL"
                    )
                ongoing = request(
                    "GET", "/api/v1/processing-jobs?state=ongoing&limit=200"
                ).json()
                check(
                    len(ongoing) < 200
                    and not any(job["type"] in NX_JOB_TYPES for job in ongoing),
                    "No existing NX jobs are queued/running before temporary qualification",
                )
                statuses = request("GET", "/api/v1/admin/cad-workers/status").json()
                if any(
                    value["configuration_source"] != "ADMIN_OVERRIDE"
                    for value in statuses.values()
                ):
                    raise RuntimeError(
                        "Temporary qualification requires existing admin overrides so restoration preserves configuration precedence"
                    )
                original_workers = request("GET", "/api/v1/admin/cad-workers").json()
                report["originalWorkerSettings"] = original_workers
                save("checks.json", report)
                request(
                    "PUT",
                    "/api/v1/admin/cad-workers",
                    json={**original_workers, "nx_url": args.temporary_worker_url},
                )
                temporary_active = True
            nx = request("GET", "/api/v1/admin/cad-workers/status").json()["nx"]
            save("worker-status.json", nx)
            capabilities = nx.get("capabilities", {})
            development = capabilities.get("development", {})
            qualified = nx[
                "processing_readiness"
            ] == "READY" and "drawing" in capabilities.get("documentKinds", [])
            enabled = development.get(
                "enabled"
            ) is True and "drawing" in development.get("documentKinds", [])
            check(
                nx["availability"] == "ONLINE" and (qualified or enabled),
                "Configured NX worker advertises drawing support before any Item is created",
            )
            for document in expected["documents"]:
                filename = document["filename"]
                if Path(filename).name != filename:
                    raise ValueError("Unsafe fixture filename")
                data = (fixture / filename).read_bytes()
                digest = hashlib.sha256(data).hexdigest()
                item_number = (
                    "NX-QA-DRAW-" + document["part_units"].upper() + "-" + run_id
                )
                staged = request(
                    "POST",
                    "/api/v1/staging",
                    json={
                        "client_staging_id": str(uuid.uuid4()),
                        "operation": "CREATE_ITEM",
                        "files": [
                            {
                                "logical_path": filename,
                                "filename": filename,
                                "byte_size": len(data),
                                "sha256": digest,
                                "mime_type": "application/octet-stream",
                            }
                        ],
                    },
                ).json()
                row = staged["files"][0]
                request(
                    "PUT",
                    row["upload_url"],
                    content=data,
                    headers={"Content-Type": "application/octet-stream"},
                )
                proposal = request(
                    "PUT",
                    f"/api/v1/staging/{staged['id']}/proposal",
                    json={
                        "expected_snapshot_version": staged["snapshot_version"],
                        "operation": "CREATE_ITEM",
                        "item": {
                            "item_number": item_number,
                            "name": "NX drawing/PMI qualification",
                            "item_type": "PART",
                        },
                        "revision": {
                            "revision_code": "A",
                            "cad_system": "Siemens NX",
                            "native_format": "PRT",
                        },
                        "identity_decisions": [
                            {"staged_file_id": row["id"], "decision": "CREATE_NEW"}
                        ],
                        "artifacts": [
                            {
                                "client_artifact_id": str(uuid.uuid4()),
                                "owner_staged_file_id": None,
                                "artifact_type": "DRAWING",
                                "name": "Generated qualification drawing",
                                "classification": "AUTHORITATIVE",
                                "relation_type": "SPECIFICATION",
                                "is_primary": True,
                                "files": [
                                    {
                                        "staged_file_id": row["id"],
                                        "reference_name": "MODEL",
                                        "role": "PRIMARY",
                                    }
                                ],
                            }
                        ],
                    },
                ).json()
                validation = request(
                    "POST", f"/api/v1/staging/{staged['id']}/validate"
                ).json()
                save(filename + ".validation.json", validation)
                ready = request(
                    "POST",
                    f"/api/v1/staging/{staged['id']}/ready",
                    json={"expected_snapshot_version": proposal["snapshot_version"]},
                ).json()
                committed = request(
                    "POST",
                    f"/api/v1/uploads/{staged['id']}/commit",
                    json={
                        "snapshot_version": ready["snapshot_version"],
                        "commit_id": str(uuid.uuid4()),
                    },
                ).json()
                save(filename + ".commit.json", committed)
                revision = committed["revision_id"]
                report["items"].append(
                    {
                        "itemNumber": item_number,
                        "revisionId": revision,
                        "sourceSha256": digest,
                    }
                )
                save("checks.json", report)
                deadline, previous = time.monotonic() + args.timeout, None
                while True:
                    jobs = request(
                        "GET", f"/api/v1/revisions/{revision}/processing-jobs"
                    ).json()
                    save(filename + ".jobs.json", jobs)
                    states = [(job["state"], job["stage"]) for job in jobs]
                    if states != previous:
                        print(item_number + ": " + json.dumps(states), flush=True)
                        previous = states
                    if any(job["state"] in {"FAILED", "CANCELLED"} for job in jobs):
                        raise AssertionError(
                            "Drawing processing failed; inspect retained job evidence"
                        )
                    if jobs and all(job["state"] == "SUCCEEDED" for job in jobs):
                        break
                    if time.monotonic() >= deadline:
                        raise TimeoutError(
                            "Drawing publication exceeded its qualification deadline"
                        )
                    time.sleep(2)
                check(
                    all(job["type"] in NX_PUBLICATION_JOB_TYPES for job in jobs),
                    "Native drawing uses NX processing",
                )
                metadata = request(
                    "GET", f"/api/v1/revisions/{revision}/metadata"
                ).json()
                save(filename + ".metadata.json", metadata)
                normalized = metadata["current"]["metadata"]
                check(
                    normalized["native"]["document_type"] == "drawing"
                    and normalized["drawings"][0]["page_count"] == 2,
                    "Platform publishes the native two-sheet drawing contract",
                )
                check(
                    len(normalized["native"]["pmi"]) == document.get("pmi_count", 3)
                    and len(normalized["drawings"][0]["entities"]) >= 14,
                    "Publication retains semantic PMI and sheet annotations",
                )
                if advanced := document.get("advanced_pmi"):
                    pmi = normalized["native"]["pmi"]
                    check(
                        any(
                            entity["type"] == "Dimension"
                            and entity["properties"].get("dimension_type") == "Angular"
                            and entity["properties"].get("native_dimension_value_unit")
                            == "degree"
                            and abs(
                                entity["properties"].get("native_dimension_value", -1)
                                - advanced["angle_degrees"]
                            )
                            < 1e-6
                            for entity in pmi
                        )
                        and any(
                            entity["type"] == "Datum"
                            and entity["properties"].get("datum_label")
                            == advanced["datum"]
                            for entity in pmi
                        )
                        and any(
                            entity["type"] == "FeatureControlFrame"
                            and entity["properties"].get("characteristic") == "Position"
                            and (frames := entity["properties"].get("frames", []))
                            and [frame["tolerance_text"] for frame in frames]
                            == advanced["composite_tolerances"]
                            and all(
                                frame["primary_datum_references"]
                                == [
                                    {
                                        "label": advanced["datum"],
                                        "material_modifier": "RegardlessOfFeatureSize",
                                        "free_state": False,
                                        "projected": False,
                                    }
                                ]
                                for frame in frames
                            )
                            for entity in pmi
                        ),
                        "Platform retains angular units, datum labels and composite frame references",
                    )
                if linked := document.get("linked_revision"):
                    for page, truth in enumerate(document["sheets"], 1):
                        check(
                            any(
                                entity["page"] == page
                                and entity["type"] == "ANNOTATION"
                                and (properties := entity.get("properties") or {}).get(
                                    "label"
                                )
                                == "REVISION"
                                and properties.get("native_expression_text")
                                == truth["linked_revision_expression"]
                                and properties.get("native_evaluated_text")
                                == linked["evaluated"]
                                for entity in normalized["drawings"][0]["entities"]
                            ),
                            "Published linked title block retains its sheet, native expression and updated value",
                        )
                artifacts = request(
                    "GET", f"/api/v1/item-revisions/{revision}/artifacts"
                ).json()
                save(filename + ".artifacts.json", artifacts)
                source = [
                    file
                    for relation in artifacts
                    if relation["artifact"]["classification"] == "AUTHORITATIVE"
                    for file in relation["artifact"]["files"]
                    if file["original_filename"] == filename
                ]
                check(
                    len(source) == 1 and source[0]["sha256"] == digest,
                    "Authoritative drawing preserves the uploaded native source hash",
                )
                derived = {
                    file["original_filename"]: (relation["artifact"], file)
                    for relation in artifacts
                    for file in relation["artifact"]["files"]
                    if relation["artifact"]["classification"] == "DERIVED"
                }
                for role in ("drawing.pdf", "siemens_nx.result-manifest.json"):
                    check(role in derived, "Platform publishes derived " + role)
                    artifact, file = derived[role]
                    check(
                        artifact["derived_from_artifact_id"] is not None,
                        "Derived drawing output preserves source lineage",
                    )
                    content = request("GET", file["download_url"]).content
                    check(
                        len(content) == file["byte_size"]
                        and hashlib.sha256(content).hexdigest() == file["sha256"],
                        "Authenticated drawing output download matches stored size and hash",
                    )
                    (evidence / (filename + "." + role)).write_bytes(content)
                    if role == "drawing.pdf":
                        pdf = PdfReader(io.BytesIO(content))
                        check(
                            len(pdf.pages) == 2,
                            "Published PDF retains both native sheets",
                        )
                        for page, truth in zip(
                            pdf.pages, document["sheets"], strict=True
                        ):
                            text = " ".join(page.extract_text().split())
                            check(
                                truth["note"] in text
                                and truth["title_value"] in "".join(text.split()),
                                "Published PDF page retains its native note and title value",
                            )
                            if linked := document.get("linked_revision"):
                                check(
                                    linked["evaluated"] in text.split()
                                    and linked["initial"] not in text.split(),
                                    "Published PDF contains the updated attribute-driven revision",
                                )
                    else:
                        manifest = json.loads(content)
                        check(
                            "drawing-pdf"
                            in {output["role"] for output in manifest["outputs"]}
                            and "glb"
                            not in {output["role"] for output in manifest["outputs"]},
                            "Drawing publication requests PDF without unrelated GLB conversion",
                        )
                check(
                    hashlib.sha256((fixture / filename).read_bytes()).hexdigest()
                    == digest,
                    "Live qualification leaves the generated local source unchanged",
                )
            report["passed"] = True
        except Exception as error:
            report["passed"] = False
            report["error"] = str(error)
            raise
        finally:
            try:
                if temporary_active:
                    current = request("GET", "/api/v1/admin/cad-workers").json()
                    if current["nx_url"] == args.temporary_worker_url:
                        restored = request(
                            "PUT",
                            "/api/v1/admin/cad-workers",
                            json={**current, "nx_url": original_workers["nx_url"]},
                        ).json()
                        report["restoredNxWorkerUrl"] = restored["nx_url"]
                        if restored["nx_url"] != original_workers["nx_url"]:
                            raise RuntimeError(
                                "NX worker configuration restoration did not match its original URL"
                            )
                    elif current["nx_url"] != original_workers["nx_url"]:
                        report["configurationChangedByAnotherOperator"] = True
                        raise RuntimeError(
                            "Another operator changed the NX target; their setting was preserved"
                        )
            except Exception as error:
                report["passed"] = False
                report["restorationError"] = str(error)
                raise
            finally:
                save("checks.json", report)
                print("Evidence: " + str(evidence), flush=True)
    print(
        f"PASS: {len(report['checks'])} live drawing/PMI/PDF publication checks",
        flush=True,
    )


if __name__ == "__main__":
    main()
