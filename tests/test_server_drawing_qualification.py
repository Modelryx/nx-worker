"""Verify temporary target restoration without contacting a server or creating managed data."""

import json
import sys
from pathlib import Path

import httpx
import pytest
import verify_server_drawing_publication as qualification


@pytest.mark.parametrize("restore_failure", [False, True])
def test_failed_preflight_restores_only_its_target_and_keeps_failure_evidence(
    monkeypatch, capsys, tmp_path, restore_failure
):
    monkeypatch.setattr(
        qualification,
        "__file__",
        str(tmp_path / "tests/verify_server_drawing_publication.py"),
    )
    monkeypatch.setenv("MODELRYX_SERVER_ROOT", str(tmp_path / "server-checkout"))
    fixture = tmp_path / "artifacts/drawing-control-test"
    fixture.mkdir(parents=True)
    (fixture / "expected.json").write_text(
        json.dumps(
            {
                "provenance": "Generated drawing/PMI qualification geometry; no user CAD inputs",
                "documents": [],
            }
        )
    )
    original = {
        "autocad_url": "http://autocad.test",
        "inventor_url": "http://inventor.test",
        "nx_url": "http://nx.test",
    }
    current = dict(original)
    writes = []
    unexpected = []

    def handle(request):
        path = request.url.path
        if path == "/api/v1/auth/login":
            assert json.loads(request.content) == {
                "username": "unit-test-user",
                "password": "unit-test-password",
            }
            return httpx.Response(200, json={"access_token": "unit-test-token"})
        if path == "/api/v1/processing-jobs":
            return httpx.Response(200, json=[])
        if path == "/api/v1/admin/cad-workers/status":
            return httpx.Response(
                200,
                json={
                    key: {
                        "configuration_source": "ADMIN_OVERRIDE",
                        "availability": "ONLINE",
                        "processing_readiness": "NOT_READY",
                        "capabilities": {},
                    }
                    for key in ("autocad", "inventor", "nx")
                },
            )
        if path == "/api/v1/admin/cad-workers":
            if request.method == "PUT":
                payload = json.loads(request.content)
                writes.append(payload)
                if len(writes) == 2 and restore_failure:
                    return httpx.Response(
                        503, json={"detail": "simulated restore failure"}
                    )
                current.update(payload)
                if len(writes) == 1:
                    current["autocad_url"] = "http://concurrent-autocad.test"
            return httpx.Response(200, json=current)
        unexpected.append(path)
        return httpx.Response(500, json={"detail": "Unexpected mutation or request"})

    real_client = httpx.Client
    monkeypatch.setattr(
        qualification.httpx,
        "Client",
        lambda **kwargs: real_client(transport=httpx.MockTransport(handle), **kwargs),
    )
    monkeypatch.setenv("MODELRYX_BOOTSTRAP_ADMIN_USERNAME", "unit-test-user")
    monkeypatch.setenv("MODELRYX_BOOTSTRAP_ADMIN_PASSWORD", "unit-test-password")
    monkeypatch.setattr(
        sys,
        "argv",
        [
            "verify_server_drawing_publication",
            "--server-url",
            "http://server.test",
            "--fixture-directory",
            str(fixture),
            "--temporary-worker-url",
            "http://temporary-nx.test",
        ],
    )
    with pytest.raises(RuntimeError if restore_failure else AssertionError):
        qualification.main()
    output = capsys.readouterr().out
    evidence = Path(output.split("Evidence: ")[-1].strip())
    report = json.loads((evidence / "checks.json").read_text())
    assert not report["passed"] and report["items"] == [] and unexpected == []
    assert len(writes) == 2
    assert writes[-1]["nx_url"] == original["nx_url"]
    assert writes[-1]["autocad_url"] == "http://concurrent-autocad.test"
    assert current["inventor_url"] == original["inventor_url"]
    if restore_failure:
        assert "restorationError" in report and "HTTP 503" in report["restorationError"]
    else:
        assert current["nx_url"] == original["nx_url"]
        assert report["restoredNxWorkerUrl"] == original["nx_url"]
