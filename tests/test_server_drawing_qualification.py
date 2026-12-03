"""Verify temporary target restoration without contacting a server or creating managed data."""

import copy
import json
import sys
from pathlib import Path

import httpx
import pytest
import verify_server_drawing_publication as qualification
from verify_server_publication import EXTERNAL_WORKERS


@pytest.mark.parametrize(
    "case", ["restored", "restore_failure", "concurrent_nx_change"]
)
def test_failed_preflight_restores_only_its_target_and_keeps_failure_evidence(
    monkeypatch, capsys, tmp_path, case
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
    original = [
        {
            "id": name,
            "url": f"http://{name}.test",
            "enabled": True,
            "capabilities": {"cadSystem": cad_system, "sourceExtensions": [extension]},
        }
        for name, cad_system, extension in (
            ("autocad", "autocad", ".dwg"),
            ("inventor", "inventor", ".ipt"),
            ("nx", "siemens_nx", ".prt"),
        )
    ]
    current = copy.deepcopy(original)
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
        if path == f"{EXTERNAL_WORKERS}/status":
            if not writes:
                return httpx.Response(
                    200, json=[{"id": "nx", "availability": "ONLINE"}]
                )
            if case == "concurrent_nx_change":
                current[2]["url"] = "http://concurrent-nx.test"
            return httpx.Response(200, json=[{"id": "nx", "availability": "OFFLINE"}])
        if path == EXTERNAL_WORKERS and request.method == "GET":
            return httpx.Response(200, json=current)
        if path == f"{EXTERNAL_WORKERS}/nx" and request.method == "PUT":
            payload = json.loads(request.content)
            writes.append(payload)
            if len(writes) == 2 and case == "restore_failure":
                return httpx.Response(503, json={"detail": "simulated restore failure"})
            current[2].update(payload)
            if len(writes) == 1:
                current[0]["url"] = "http://concurrent-autocad.test"
            return httpx.Response(200, json=current[2])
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
    with pytest.raises(AssertionError if case == "restored" else RuntimeError):
        qualification.main()
    output = capsys.readouterr().out
    evidence = Path(output.split("Evidence: ")[-1].strip())
    report = json.loads((evidence / "checks.json").read_text())
    assert not report["passed"] and report["items"] == [] and unexpected == []
    assert writes[0] == {"url": "http://temporary-nx.test", "enabled": True}
    assert current[0]["url"] == "http://concurrent-autocad.test"
    assert current[1] == original[1]
    if case == "concurrent_nx_change":
        assert len(writes) == 1 and current[2]["url"] == "http://concurrent-nx.test"
        assert report["configurationChangedByAnotherOperator"]
    else:
        assert writes[1:] == [{"url": original[2]["url"], "enabled": True}]
        if case == "restore_failure":
            assert "HTTP 503" in report["restorationError"]
        else:
            assert current[2] == original[2]
            assert report["restoredNxWorkerUrl"] == original[2]["url"]
