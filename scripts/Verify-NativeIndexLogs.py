#!/usr/bin/env python3
"""Read-only offline verifier for the native material-index run logs (currently 1.5.6 + retained 1.5.4-rc2 contract).

Each BepInEx log is classified by the ItemMarkerProMax build that actually loaded. A single log can show an
independent sender sample or a complete receiver sample, but the logs carry no match/round identifier and no
batch identifier, so two logs alone never prove they came from two ends of the same match or from the same
batch. The overall verdict therefore stays UNVERIFIED unless the caller supplies explicit externally verified
pair correspondence (--confirmed-pair REF):
  * PASS   only with --confirmed-pair, two distinct non-derived logs both loaded >= 1.5.6, each with a ready
           [NB] index: in the same load cycle as a real InLevel entry, one independent sender sample
           ([NB] share: addressed>0 queued>0), one complete receiver sample ([NB] receive: entries fully
           accounted for, applied>0, no unresolved/unmarkable/expired/pending residue, pickup match), both
           with HitchRadar, no ItemMarkerProMax error/exception, and in the latest load cycle an ordered
           ItemMarkerProMax startup sequence: harmony patchall begin -> harmony patchall done ->
           [DIAG] build: 1.5.6 paced NB visibility + stack-safe custom-data hooks + marker-side bottom anchor
           + placement diagnostics -> ItemMarkerProMax 1.5.6 loaded -> [DIAG] startup: init complete.
           The build marker must correspond strictly to the version that actually loaded: 1.5.6 requires
           that exact 1.5.6 marker, and the retained 1.5.4-rc2 contract (used by the legacy self-test cases)
           requires 1.5.4-rc2. A missing marker (init never completed) cannot pass; markers from another
           logger, out-of-order markers, mixed loading/loaded/build versions, or an old candidate build
           marker (e.g. 1.5.4-rc1, or 1.5.4-rc2 under a 1.5.6 target) fail; earlier load cycles are never
           credited to the latest cycle.
  * UNVERIFIED (exit 2): incomplete evidence or incomplete init (startup_incomplete_init /
          startup_not_reached_init_complete), a partial receiver, deferred/expired/pending residue,
          missing second end, same-process or appended copies, or two logs without correspondence proof.
  * OLD_BASELINE_NOT_PASS (exit 2): every supplied log is the 1.5.3 baseline (warmup lookups=8, no
          [NB] index:). Printed as control evidence only, never as a new-build PASS.
  * FAIL (exit 1): a new-looking log still runs the old scene warmup, reports an ItemMarkerProMax
           error/exception, mixes an old 1.5.3 log into the pair, loads a version below the target, has a
           build marker that does not match the loaded version, has out-of-order startup markers, or has
           startup markers from a foreign logger.

Read-only by construction: files are opened for reading only and nothing is written to disk. --self-test runs
in-memory synthetic fixtures to check the decision table itself; those results are labelled SELF_TEST and are
not real evidence.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
from pathlib import Path

EXPECTED_NEW = (1, 5, 6)
OLD_BASELINE = (1, 5, 3)
LEGACY_RC2 = (1, 5, 4)

LINE_RE = re.compile(r"^\[(\w+)\s*:([^\]]*)\]\s?(.*)$")
LOADING_RE = re.compile(r"Loading \[ItemMarkerProMax\s+([0-9][0-9A-Za-z.\-]*)\]")
LOADED_RE = re.compile(r"ItemMarkerProMax\s+([0-9][0-9A-Za-z.\-]*)\s+loaded")
LEVEL_STATE_RE = re.compile(r"\bstate=(InLevel|Loading|StopElevatorRide|ReadyToStopElevatorRide|Generating|ReadyToStartLevel)\b")
IN_LEVEL_RE = re.compile(r"\bstate=InLevel\b")
RADAR_WHO_RE = re.compile(r"\bwho=([^\s]+)")
IM_WHO_RE = re.compile(r"ItemMarkerProMax:[^,:]+:([0-9]+(?:\.[0-9]+)?)ms")
PICKUP_RE = re.compile(r"^(\d+)/(\d+)$")

STARTUP_BEGIN = "[DIAG] startup: harmony patchall begin"
STARTUP_DONE = "[DIAG] startup: harmony patchall done"
STARTUP_INIT = "[DIAG] startup: init complete"
BUILD_154_RC2 = "[DIAG] build: 1.5.4-rc2"
BUILD_156 = ("[DIAG] build: 1.5.6 scan/share prep trim + paced NB visibility + stack-safe custom-data hooks "
             "+ marker-side bottom anchor + placement diagnostics")


def build_marker_matches(version: tuple[int, ...] | None, text: str) -> bool:
    if version == LEGACY_RC2:
        return BUILD_154_RC2 in text
    if version == EXPECTED_NEW:
        return text.strip() == BUILD_156
    return False


def parse_version(text: str) -> tuple[int, ...] | None:
    parts = re.findall(r"\d+", text or "")
    if not parts:
        return None
    return tuple(int(part) for part in parts)


def field(text: str, name: str) -> str | None:
    match = re.search(r"(?:^|\s)" + re.escape(name) + r"=([^\s]+)", text)
    return match.group(1) if match else None


def as_int(value: str | None) -> int | None:
    if value is None:
        return None
    try:
        return int(value)
    except ValueError:
        return None


def as_float(value: str | None) -> float | None:
    if value is None:
        return None
    try:
        return float(value)
    except ValueError:
        return None


def parse_pickup(message: str) -> tuple[int | None, int | None]:
    raw = field(message, "pickupApplied/Received")
    if not raw:
        return None, None
    found = PICKUP_RE.match(raw)
    if not found:
        return None, None
    return int(found.group(1)), int(found.group(2))



def is_pure_duplicate_echo(entry: dict) -> bool:
    """An already-locally-marked batch re-received whole: every entry duplicate, nothing applied or left over."""
    entries = entry["entries"] or 0
    if entries <= 0 or entry["applied"] != 0 or entry["duplicate"] != entries:
        return False
    if any((entry[name] or 0) != 0 for name in (
            "unresolved", "unmarkable", "deferred", "pending",
            "pending_applied", "pending_expired", "pending_local")):
        return False
    applied, received = entry["pickup_applied"], entry["pickup_received"]
    return applied == 0 and received is not None and 0 <= received <= entries

def classify_log(name: str, text: str) -> dict:
    lines = text.splitlines()
    loaded_versions: list[tuple[int, ...]] = []
    warmup: list[dict] = []
    index_lines: list[dict] = []
    shares: list[dict] = []
    receives: list[dict] = []
    pending_receipts: list[dict] = []
    errors: list[dict] = []
    warnings: list[dict] = []
    hitch_lines = 0
    hitch_after_plugin = 0
    hitch_max_im_ms = 0.0
    hitch_im_frames: list[int] = []
    in_level_lines: list[int] = []
    squad_values: set[str] = set()
    plugin_loaded_line: int | None = None
    cycle_start = 0
    startup_events: dict[str, list] = {"begin": [], "done": [], "build": [], "init_complete": []}
    foreign_markers: list[dict] = []
    loaded_lines: list[dict] = []
    loading_lines: list[dict] = []

    for number, line in enumerate(lines, 1):
        match = LINE_RE.match(line)
        level = match.group(1) if match else ""
        logger = match.group(2).strip() if match else ""
        message = match.group(3) if match else line

        for regex in (LOADING_RE, LOADED_RE):
            found = regex.search(line)
            if found:
                parsed = parse_version(found.group(1))
                if parsed is not None:
                    loaded_versions.append(parsed)
                if regex is LOADING_RE:
                    cycle_start = number
                    loading_lines.append({"line": number, "version": found.group(1)})
                if regex is LOADED_RE and logger == "ItemMarkerProMax":
                    loaded_lines.append({"line": number, "version": found.group(1)})
                if regex is LOADED_RE and plugin_loaded_line is None:
                    plugin_loaded_line = number

        if "HitchRadar" in line or ("HitchRadar" in logger):
            hitch_lines += 1
            if plugin_loaded_line is not None:
                hitch_after_plugin += 1
            squad_found = re.search(r"\bsquad=([A-Za-z0-9_-]+)", line)
            if squad_found:
                squad_values.add(squad_found.group(1))
            who = RADAR_WHO_RE.search(line)
            if who and "ItemMarkerProMax" in who.group(1):
                for ms_text in IM_WHO_RE.findall(who.group(1)):
                    ms = float(ms_text)
                    if ms > hitch_max_im_ms:
                        hitch_max_im_ms = ms
                frame_found = re.search(r"\bframe=(\d+)", line)
                if frame_found and len(hitch_im_frames) < 16:
                    hitch_im_frames.append(int(frame_found.group(1)))

        if LEVEL_STATE_RE.search(line):
            if IN_LEVEL_RE.search(line):
                in_level_lines.append(number)
        diag_hit = any(marker in message for marker in (STARTUP_BEGIN, STARTUP_DONE, STARTUP_INIT)) or "[DIAG] build:" in message
        if logger == "ItemMarkerProMax":
            if STARTUP_BEGIN in message:
                startup_events["begin"].append(number)
            if STARTUP_DONE in message:
                startup_events["done"].append(number)
            if "[DIAG] build:" in message:
                startup_events["build"].append({"line": number, "text": message.strip()[:200]})
            if STARTUP_INIT in message:
                startup_events["init_complete"].append(number)
        elif diag_hit:
            foreign_markers.append({"line": number, "logger": logger or "?", "text": message.strip()[:160]})

        if logger == "ItemMarkerProMax":
            if "[NB] warmup:" in message:
                warmup.append({
                    "line": number,
                    "lookups": as_int(field(message, "lookups")),
                    "lookup_ms": as_float(field(message, "lookupMs")),
                    "examined": as_int(field(message, "examined")),
                    "hosted": as_int(field(message, "hosted")),
                })
            if "[NB] index:" in message:
                index_lines.append({
                    "line": number,
                    "body": message.split("[NB] index:", 1)[1].strip(),
                    "has_level_context": bool(re.search(r"\b(phase|state|level|trigger|entered)=", message)),
                    "ready": as_int(field(message, "ready")),
                    "settled": as_int(field(message, "settled")),
                    "registered": as_int(field(message, "registered")),
                    "available": as_int(field(message, "available")),
                    "markers": as_int(field(message, "markers")),
                    "errors": as_int(field(message, "errors")),
                    "not_ready": as_int(field(message, "notReady")),
                    "ms": as_float(field(message, "ms")),
                    "max_ms": as_float(field(message, "maxMs")),
                })
            if "[NB] share:" in message:
                shares.append({
                    "line": number,
                    "local": as_int(field(message, "local")),
                    "identified": as_int(field(message, "identified")),
                    "addressed": as_int(field(message, "addressed")),
                    "queued": as_int(field(message, "queued")),
                    "steam_scope": field(message, "steamScope"),
                    "roster": as_int(field(message, "roster")),
                    "compatible": as_int(field(message, "compatible")),
                })
            if "[NB] receive:" in message:
                pickup_applied, pickup_received = parse_pickup(message)
                receives.append({
                    "line": number,
                    "entries": as_int(field(message, "entries")),
                    "applied": as_int(field(message, "applied")),
                    "unresolved": as_int(field(message, "unresolved")),
                    "duplicate": as_int(field(message, "duplicate")),
                    "unmarkable": as_int(field(message, "unmarkable")),
                    "items": as_int(field(message, "items")),
                    "facilities": as_int(field(message, "facilities")),
                    "pickup": field(message, "pickupApplied/Received"),
                    "pickup_applied": pickup_applied,
                    "pickup_received": pickup_received,
                    "deferred": as_int(field(message, "deferred")),
                    "pending": as_int(field(message, "pending")),
                    "pending_applied": as_int(field(message, "pendingApplied")),
                    "pending_expired": as_int(field(message, "pendingExpired")),
                    "pending_local": as_int(field(message, "pendingLocal")),
                })
            if "[NB] pending:" in message:
                pending_receipts.append({
                    "line": number,
                    "applied": as_int(field(message, "applied")),
                    "expired": as_int(field(message, "expired")),
                    "local": as_int(field(message, "local")),
                })
            if level in ("Error", "Fatal") or "Exception" in message or "session-mark operation failed" in message:
                errors.append({"line": number, "level": level, "text": message[:240]})
            elif level == "Warning":
                blocking = "dedicated session-mark channel is unavailable" in message or "shared-scan format allows" in message
                warnings.append({"line": number, "text": message[:200], "blocking": blocking})
                if blocking:
                    errors.append({"line": number, "level": level, "text": message[:240]})

        if "[NB]" in line and "Exception" in line and not any(e["line"] == number for e in errors):
            errors.append({"line": number, "level": level, "text": message[:240]})

    cycle_begin = [n for n in startup_events["begin"] if n >= cycle_start]
    cycle_done = [n for n in startup_events["done"] if n >= cycle_start]
    cycle_init = [n for n in startup_events["init_complete"] if n >= cycle_start]
    cycle_builds = [b for b in startup_events["build"] if b["line"] >= cycle_start]
    cycle_loaded = [entry for entry in loaded_lines if entry["line"] >= cycle_start]
    cycle_loading = [entry for entry in loading_lines if entry["line"] >= cycle_start]
    cycle_foreign = [f for f in foreign_markers if f["line"] >= cycle_start]
    loading_version = parse_version(cycle_loading[-1]["version"]) if cycle_loading else None
    loaded_in_cycle = parse_version(cycle_loaded[0]["version"]) if cycle_loaded else None
    anchor_version = loaded_in_cycle or loading_version
    matched_builds = [b for b in cycle_builds if build_marker_matches(anchor_version, b["text"])]
    mismatched_builds = [b for b in cycle_builds if b not in matched_builds]
    version_mismatch = bool(cycle_loading and cycle_loaded) and len(
        {parse_version(entry["version"]) for entry in cycle_loading + cycle_loaded}) > 1
    startup_issues: list[str] = []
    missing_markers: list[str] = []
    if not cycle_begin:
        missing_markers.append("harmony_begin")
    if not cycle_done:
        missing_markers.append("harmony_done")
    if not matched_builds:
        missing_markers.append("build_marker")
    if not cycle_loaded:
        missing_markers.append("loaded_line")
    if not cycle_init:
        missing_markers.append("init_complete")
    if version_mismatch:
        startup_issues.append("startup_version_mismatch:loading=" + cycle_loading[-1]["version"]
                              + ",loaded=" + cycle_loaded[0]["version"])
    if cycle_foreign:
        startup_issues.append("startup_marker_not_from_plugin:" + ",".join(
            f"line={f['line']}:logger={f['logger']}" for f in cycle_foreign[:4]))
    if mismatched_builds:
        startup_issues.append("startup_build_marker_mismatch:" + mismatched_builds[-1]["text"][:160])
    if missing_markers:
        startup_issues.append("startup_incomplete_init:missing=" + ",".join(missing_markers))
        if "init_complete" in missing_markers:
            startup_issues.append("startup_not_reached_init_complete")
    elif not cycle_foreign and not mismatched_builds and not version_mismatch:
        order = [
            ("harmony_begin", cycle_begin[0]),
            ("harmony_done", cycle_done[0]),
            ("build_marker", matched_builds[0]["line"]),
            ("loaded_line", cycle_loaded[0]["line"]),
            ("init_complete", cycle_init[0]),
        ]
        if [line for _, line in order] != sorted(line for _, line in order):
            startup_issues.append("startup_markers_out_of_order:" + ",".join(f"{tag}@{line}" for tag, line in order))
    if (cycle_foreign or mismatched_builds or version_mismatch
            or any(i.startswith("startup_markers_out_of_order") for i in startup_issues)):
        startup_state = "INVALID_BUILD_OR_FOREIGN"
    elif any(i.startswith("startup_incomplete_init") for i in startup_issues):
        startup_state = "INCOMPLETE_INIT"
    elif startup_issues:
        startup_state = "INCOMPLETE"
    else:
        startup_state = "BUILD_MATCHED_INIT_COMPLETE"
    startup_ok = startup_state == "BUILD_MATCHED_INIT_COMPLETE"
    startup_lines = {
        "cycle_start": cycle_start,
        "harmony_begin": cycle_begin[0] if cycle_begin else None,
        "harmony_done": cycle_done[0] if cycle_done else None,
        "build": (matched_builds[0] if matched_builds else cycle_builds[-1])["line"] if cycle_builds else None,
        "loaded": cycle_loaded[0]["line"] if cycle_loaded else None,
        "init_complete": cycle_init[0] if cycle_init else None,
    }
    loaded = loaded_versions[-1] if loaded_versions else None
    old_scene_warmup = [w for w in warmup if w["lookups"] is not None and w["lookups"] >= 8]
    cycle_index_lines = [entry for entry in index_lines if entry["line"] >= cycle_start]
    cycle_in_level = [number for number in in_level_lines if number >= cycle_start]
    has_real_inlevel = len(cycle_in_level) > 0
    ready_index_samples = [
        entry for entry in cycle_index_lines
        if entry["ready"] == 1 and entry["settled"] == 1
        and (entry["errors"] or 0) == 0 and (entry["not_ready"] or 0) == 0
    ]
    ready_level_samples = ready_index_samples if has_real_inlevel else []
    index_peak_ms = max(
        (entry["max_ms"] for entry in cycle_index_lines if entry["max_ms"] is not None),
        default=None,
    )
    applied_shares = [s for s in shares if (s["addressed"] or 0) > 0 and (s["queued"] or 0) > 0]
    share_ok = len(applied_shares) > 0

    pending_applied_max = max(
        [r["pending_applied"] or 0 for r in receives]
        + [p["applied"] or 0 for p in pending_receipts]
        + [0]
    )
    pending_expired_max = max(
        [r["pending_expired"] or 0 for r in receives]
        + [p["expired"] or 0 for p in pending_receipts]
        + [0]
    )
    pending_local_max = max(
        [r["pending_local"] or 0 for r in receives]
        + [p["local"] or 0 for p in pending_receipts]
        + [0]
    )
    last_receive = receives[-1] if receives else None
    pending_cleared_after = bool(
        last_receive and any(p["line"] > last_receive["line"] for p in pending_receipts)
    )
    final_pending = 0 if pending_cleared_after else (last_receive["pending"] if last_receive else None)

    receive_problems: list[str] = []
    for entry in receives:
        if (entry["unresolved"] or 0) > 0:
            receive_problems.append("unresolved")
        if (entry["unmarkable"] or 0) > 0:
            receive_problems.append("unmarkable")
        if (entry["pending_expired"] or 0) > 0:
            receive_problems.append("expired")
        if (entry["pickup_applied"] is not None and entry["pickup_received"] is not None
                and entry["pickup_applied"] != entry["pickup_received"]
                and not is_pure_duplicate_echo(entry)):
            receive_problems.append("pickup_mismatch")
    if pending_expired_max > 0:
        receive_problems.append("expired")
    if final_pending is not None and final_pending > 0:
        receive_problems.append("pending_unresolved")
    receive_problems = sorted(set(receive_problems))

    complete_lines = []
    for entry in receives:
        if not entry["entries"] or entry["entries"] <= 0 or not entry["applied"] or entry["applied"] <= 0:
            continue
        if (entry["unresolved"] or 0) != 0 or (entry["unmarkable"] or 0) != 0 or (entry["duplicate"] or 0) != 0:
            continue
        if (entry["pickup_applied"] is not None and entry["pickup_received"] is not None
                and entry["pickup_applied"] != entry["pickup_received"]):
            continue
        deferred = entry["deferred"] or 0
        if entry["applied"] + deferred != entry["entries"]:
            continue
        if deferred > 0:
            if pending_applied_max < deferred:
                continue
            if pending_expired_max != 0:
                continue
            if final_pending not in (0, None):
                continue
        complete_lines.append(entry)
    if receives and not complete_lines:
        receive_problems.append("no_complete_applied_batch")
        receive_problems = sorted(set(receive_problems))

    receive_sample_ok = bool(complete_lines) and not receive_problems
    receive_status = "MISSING" if not receives else ("PASS" if receive_sample_ok else "INCOMPLETE")
    sender_status = "MISSING" if not shares else ("PASS" if share_ok else "INCOMPLETE")
    is_old = loaded is not None and loaded <= OLD_BASELINE and not cycle_index_lines
    is_new_like = loaded is not None and loaded >= EXPECTED_NEW
    return {
        "_raw": text,
        "name": name,
        "sha256": hashlib.sha256(text.encode("utf-8", "replace")).hexdigest(),
        "loaded_version": ".".join(str(p) for p in loaded) if loaded else None,
        "loaded_versions_seen": [".".join(str(p) for p in v) for v in loaded_versions],
        "is_old_baseline": is_old,
        "is_new_version": is_new_like,
        "startup_state": startup_state,
        "startup_ok": startup_ok,
        "startup_issues": startup_issues,
        "startup_lines": startup_lines,
        "index_lines": len(cycle_index_lines),
        "index_all_lines": len(index_lines),
        "index_level_samples": len(ready_level_samples),
        "index_ready_samples": len(ready_index_samples),
        "index_ready_level_samples": len(ready_level_samples),
        "index_sample_lines": [entry["line"] for entry in cycle_index_lines[:8]],
        "index_ready_lines": [entry["line"] for entry in ready_level_samples[:8]],
        "index_peak_ms": index_peak_ms,
        "real_inlevel": len(cycle_in_level),
        "real_inlevel_lines": cycle_in_level[:8],
        "has_real_inlevel": has_real_inlevel,
        "old_scene_warmup": len(old_scene_warmup),
        "old_warmup_lookup_ms": [w["lookup_ms"] for w in warmup],
        "share_lines": len(shares),
        "share_addressed": len(applied_shares),
        "share_queued_max": max((s["queued"] or 0 for s in shares), default=0),
        "share_ok": share_ok,
        "sender_status": sender_status,
        "receive_lines": len(receives),
        "receive_applied_total": sum((r["applied"] or 0) for r in receives),
        "receive_entries_total": sum((r["entries"] or 0) for r in receives),
        "receive_unresolved_total": sum((r["unresolved"] or 0) for r in receives),
        "receive_duplicate_total": sum((r["duplicate"] or 0) for r in receives),
        "receive_unmarkable_total": sum((r["unmarkable"] or 0) for r in receives),
        "receive_deferred_total": sum((r["deferred"] or 0) for r in receives),
        "receive_pending_max": final_pending,
        "pending_applied_max": pending_applied_max,
        "pending_expired_max": pending_expired_max,
        "pending_local_max": pending_local_max,
        "receive_problems": receive_problems,
        "receive_sample_ok": receive_sample_ok,
        "receive_status": receive_status,
        "receive_detail": receives[:8],
        "pending_receipts": pending_receipts[:8],
        "errors": errors,
        "warnings": warnings,
        "hitchradar_lines": hitch_lines,
        "hitchradar_after_plugin": hitch_after_plugin,
        "hitchradar_itemmarker_max_ms": hitch_max_im_ms,
        "hitchradar_itemmarker_frames": hitch_im_frames,
        "squad": sorted(squad_values),
    }


def is_derived_copy(left: dict, right: dict) -> bool:
    left_text = (left.get("_raw") or "").strip()
    right_text = (right.get("_raw") or "").strip()
    if not left_text or not right_text:
        return False
    return left_text == right_text or left_text.startswith(right_text) or right_text.startswith(left_text)


def evaluate(logs: list[dict], expect_new: tuple[int, ...] = EXPECTED_NEW, pair_evidence: str | None = None) -> dict:
    reasons: list[str] = []
    if not logs:
        return {"verdict": "UNVERIFIED", "exit": 2, "reasons": ["no_logs_supplied"], "logs": [],
                "samples": {"sender": "MISSING", "receiver": "MISSING"},
                "pair_confirmed": False, "pair_evidence": None, "correlation": "UNPROVEN"}

    old_logs = [log for log in logs if log["is_old_baseline"]]
    new_logs = [
        log for log in logs
        if not log["is_old_baseline"]
        and (parse_version(log["loaded_version"] or "") or ()) >= expect_new
        and log["index_lines"] > 0
    ]

    if all(log["is_old_baseline"] for log in logs):
        reasons.append("all_logs_are_old_1_5_3_baseline")
        reasons.append("old_warmup_lines_are_control_only_not_new_build_evidence")
        return {"verdict": "OLD_BASELINE_NOT_PASS", "exit": 2, "reasons": reasons, "logs": logs,
                "samples": {
                    "sender": "OLD_BASELINE",
                    "receiver": "OLD_BASELINE",
                },
                "pair_confirmed": False, "pair_evidence": None, "correlation": "UNPROVEN"}

    if old_logs:
        reasons.append("old_1_5_3_log_present_in_pair")
        return {"verdict": "FAIL", "exit": 1, "reasons": reasons, "logs": logs,
                "samples": {"sender": "INVALID", "receiver": "INVALID"},
                "pair_confirmed": False, "pair_evidence": None, "correlation": "UNPROVEN"}

    for log in logs:
        if log["loaded_version"] is None:
            reasons.append("missing_loaded_version:" + log["name"])
        elif tuple(parse_version(log["loaded_version"]) or ()) < expect_new:
            reasons.append("loaded_version_below_" + ".".join(str(p) for p in expect_new) + ":" + log["name"] + "=" + log["loaded_version"])
        if log["index_lines"] == 0:
            reasons.append("missing_NB_index_receipt:" + log["name"])
        elif log["index_ready_samples"] == 0:
            reasons.append("index_receipt_not_ready:" + log["name"])
        elif not log["has_real_inlevel"]:
            reasons.append("missing_real_inlevel_entry_in_load_cycle:" + log["name"])
        elif log["index_ready_level_samples"] == 0:
            reasons.append("missing_new_level_entry_index_sample:" + log["name"])
        if log["old_scene_warmup"] > 0:
            reasons.append("old_scene_warmup_lookups_8_present:" + log["name"])
        if log["errors"]:
            reasons.append("itemmarker_error_or_exception:" + log["name"])
        if log["hitchradar_lines"] == 0:
            reasons.append("missing_hitchradar:" + log["name"])
        if not log["startup_ok"]:
            for issue in log["startup_issues"]:
                key, _, detail = issue.partition(":")
                reasons.append(key + ":" + log["name"] + (":" + detail if detail else ""))
            if not log["startup_issues"]:
                reasons.append("startup_not_build_matched_init_complete:" + log["name"])
        if log["receive_lines"] > 0 and not log["receive_sample_ok"]:
            detail = ",".join(log["receive_problems"]) or "incomplete"
            reasons.append("incomplete_receive_sample:" + log["name"] + ":" + detail)

    derived = False
    for index in range(len(logs)):
        for other in range(index + 1, len(logs)):
            if is_derived_copy(logs[index], logs[other]):
                derived = True
    if derived:
        reasons.append("same_process_log_or_appended_copy_not_two_ends")

    distinct = {log["sha256"]: log for log in logs}
    if len(distinct) < 2:
        reasons.append("missing_dual_ends_distinct_logs")

    sender_logs = [log for log in new_logs if log["share_ok"]]
    receiver_logs = [log for log in new_logs if log["receive_sample_ok"]]
    if not sender_logs:
        reasons.append("missing_share_addressed_queued_sender_sample")
    if not receiver_logs:
        reasons.append("missing_complete_receive_applied_receiver_sample")

    paired = False
    for sender in sender_logs:
        for receiver in receiver_logs:
            if sender["sha256"] != receiver["sha256"] and not is_derived_copy(sender, receiver):
                paired = True
    if len(distinct) >= 2 and sender_logs and receiver_logs and not paired:
        reasons.append("share_and_receive_only_on_same_or_derived_log")

    confirmed = bool((pair_evidence or "").strip())
    if not confirmed:
        reasons.append("dual_end_same_match_not_provable_from_logs")

    sender_status = "PASS" if sender_logs else (
        "INCOMPLETE" if any(log["sender_status"] == "INCOMPLETE" for log in new_logs) else "MISSING"
    )
    receiver_status = "PASS" if receiver_logs else (
        "INCOMPLETE" if any(log["receive_status"] == "INCOMPLETE" for log in new_logs) else "MISSING"
    )
    result = {
        "verdict": None,
        "exit": None,
        "reasons": reasons,
        "logs": logs,
        "samples": {"sender": sender_status, "receiver": receiver_status},
        "pair_confirmed": confirmed,
        "pair_evidence": (pair_evidence or "").strip() or None,
        "correlation": "EXTERNALLY_CONFIRMED" if confirmed else "UNPROVEN",
    }
    if reasons:
        fatal_prefixes = (
            "itemmarker_error", "old_scene_warmup", "missing_loaded_version",
            "loaded_version_below", "old_1_5_3_log_present",
            "startup_marker_not_from_plugin", "startup_build_marker_mismatch",
            "startup_version_mismatch", "startup_markers_out_of_order",
        )
        verdict = "FAIL" if any(r.startswith(fatal_prefixes) for r in reasons) else "UNVERIFIED"
        result["verdict"] = verdict
        result["exit"] = 1 if verdict == "FAIL" else 2
        return result

    result["verdict"] = "PASS"
    result["exit"] = 0
    return result


def render_text(result: dict) -> str:
    out = [f"VERDICT={result['verdict']}", f"EXIT={result['exit']}"]
    for reason in result["reasons"]:
        out.append("REASON=" + reason)
    samples = result.get("samples", {})
    out.append("SAMPLE_SENDER=" + str(samples.get("sender")))
    out.append("SAMPLE_RECEIVER=" + str(samples.get("receiver")))
    out.append("PAIR_CORRELATION=" + str(result.get("correlation")))
    if result.get("pair_evidence"):
        out.append("PAIR_EVIDENCE=" + str(result["pair_evidence"]))
    for log in result["logs"]:
        peak = "none" if log["index_peak_ms"] is None else str(log["index_peak_ms"])
        out.append(
            "LOG=" + log["name"]
            + " version=" + str(log["loaded_version"])
            + " new=" + str(log["is_new_version"])
            + " startup=" + str(log["startup_state"])
            + " old153=" + str(log["is_old_baseline"])
            + " indexReady=" + str(log["index_ready_samples"]) + "/" + str(log["index_lines"])
            + "/levelSamples=" + str(log["index_ready_level_samples"])
            + " indexPeakMs=" + peak
            + " realInLevel=" + str(log["real_inlevel"])
            + " oldWarmup=" + str(log["old_scene_warmup"]) + " lookupMs=" + ",".join(str(v) for v in log["old_warmup_lookup_ms"])
            + " share=" + str(log["share_lines"]) + "/addressed=" + str(log["share_addressed"]) + "/queuedMax=" + str(log["share_queued_max"])
            + " receive=" + str(log["receive_lines"]) + "/applied=" + str(log["receive_applied_total"])
            + "/entries=" + str(log["receive_entries_total"])
            + "/unresolved=" + str(log["receive_unresolved_total"])
            + "/duplicate=" + str(log["receive_duplicate_total"])
            + "/unmarkable=" + str(log["receive_unmarkable_total"])
            + " deferred=" + str(log["receive_deferred_total"])
            + " pendingMax=" + str(log["receive_pending_max"])
            + " pendingAppliedMax=" + str(log["pending_applied_max"])
            + " pendingExpiredMax=" + str(log["pending_expired_max"])
            + " pendingLocalMax=" + str(log["pending_local_max"])
            + " receiveSample=" + str(log["receive_status"])
            + "(" + ",".join(log["receive_problems"]) + ")"
            + " errors=" + str(len(log["errors"])) + " warnings=" + str(len(log["warnings"]))
            + " hitchradar=" + str(log["hitchradar_lines"]) + "/imMaxMs=" + str(log["hitchradar_itemmarker_max_ms"])
            + " squad=" + ",".join(log["squad"])
        )
        if log["startup_issues"]:
            out.append("  STARTUP_ISSUES=" + json.dumps(log["startup_issues"], ensure_ascii=False, separators=(",", ":")))
        if log.get("startup_lines"):
            out.append("  STARTUP_LINES=" + json.dumps(log["startup_lines"], ensure_ascii=False, separators=(",", ":")))
        if log["receive_detail"]:
            out.append("  RECEIVE=" + json.dumps(log["receive_detail"], ensure_ascii=False, separators=(",", ":")))
        if log["pending_receipts"]:
            out.append("  PENDING=" + json.dumps(log["pending_receipts"], ensure_ascii=False, separators=(",", ":")))
        if log["old_scene_warmup"]:
            out.append("  OLD_WARMUP_CONTROL_ONLY=lookups=8 lookupMs=" + ",".join(str(v) for v in log["old_warmup_lookup_ms"]))
        if log["errors"]:
            out.append("  ERRORS=" + json.dumps(log["errors"][:4], ensure_ascii=False, separators=(",", ":")))
    return "\n".join(out)


def public_result(result: dict) -> dict:
    clean = dict(result)
    clean["logs"] = [
        {key: value for key, value in log.items() if not key.startswith("_")}
        for log in result["logs"]
    ]
    return clean


def build_self_test_fixtures() -> dict[str, str]:
    def head(version: str, startup: str = "matched", loading_version: str | None = None,
             build: str | None = None) -> str:
        loading = f"[Info   :   BepInEx] Loading [ItemMarkerProMax {loading_version or version}]\n"
        loaded = f"[Info   :ItemMarkerProMax] ItemMarkerProMax {version} loaded\n"
        if version not in ("1.5.4", "1.5.6"):
            return loading + loaded
        if build is None:
            build = (BUILD_154_RC2 + " stack-safe custom-data hooks + marker-side bottom anchor + placement diagnostics"
                     if version == "1.5.4" else BUILD_156)
        begin = "[Info   :ItemMarkerProMax] [DIAG] startup: harmony patchall begin\n"
        done = "[Info   :ItemMarkerProMax] [DIAG] startup: harmony patchall done\n"
        build_line = f"[Info   :ItemMarkerProMax] {build}\n"
        init = "[Info   :ItemMarkerProMax] [DIAG] startup: init complete\n"
        if startup == "matched":
            return loading + begin + done + build_line + loaded + init
        if startup == "not_reached_init":
            return loading + begin + done + build_line + loaded
        if startup == "out_of_order":
            return loading + done + begin + build_line + loaded + init
        if startup == "old_rc1":
            return loading + begin + done + (
                "[Info   :ItemMarkerProMax] [DIAG] build: 1.5.4-rc1 first candidate\n"
            ) + loaded + init
        if startup == "foreign_logger":
            foreign = "[Info   :HawCore] "
            return (loading + foreign + "[DIAG] startup: harmony patchall begin\n"
                    + foreign + "[DIAG] startup: harmony patchall done\n"
                    + foreign + build + "\n"
                    + loaded + foreign + "[DIAG] startup: init complete\n")
        raise ValueError("unknown startup fixture: " + startup)

    def in_level(squad: str) -> str:
        return (
            "[Warning:HitchRadar] [RADAR] Freeze frame=100 ms=90.0 who=ItemMarkerProMax:ItemMarkerHost.Update:6.0ms "
            f"state=InLevel squad={squad}\n"
        )

    index_ready = (
        "[Info   :ItemMarkerProMax] [NB] index: ready=1 settled=1 registered=22 available=22 markers=22 pending=0 zones=3 "
        "sources=Setup=1,Spawn=1,Replication=2,Container=3,Placement=4 "
        "kinds=Item=7,ComputerTerminal=15,HydrostasisUnit=0,BulkheadController=0,PowerGenerator=0,ResourceContainer=0,WeakDoor=0,SecurityDoor=0 "
        "slices=5 ms=12.5 maxMs=4.2 errors=0 notReady=0\n"
    )
    index_not_ready = (
        "[Info   :ItemMarkerProMax] [NB] index: ready=0 settled=0 registered=0 available=0 markers=0 pending=22 zones=0 "
        "sources=Setup=0,Spawn=0,Replication=0,Container=0,Placement=0 "
        "kinds=Item=0,ComputerTerminal=0,HydrostasisUnit=0,BulkheadController=0,PowerGenerator=0,ResourceContainer=0,WeakDoor=0,SecurityDoor=0 "
        "slices=0 ms=0 maxMs=0 errors=0 notReady=1\n"
    )
    share = (
        "[Info   :ItemMarkerProMax] [NB] share: local=22 identified=22 steamScope=True roster=4 compatible=1 addressed=1 queued=1 "
        "kinds=ResourcePack=7/7 Terminal=15/15 pickupReplicated=7\n"
    )
    receive_complete = (
        "[Info   :ItemMarkerProMax] [NB] receive: entries=22 applied=22 unresolved=0 duplicate=0 unmarkable=0 items=7 facilities=15 "
        "pickupApplied/Received=7/7 deferred=0 pending=0 pendingApplied=0 pendingExpired=0 pendingLocal=0\n"
    )
    old = head("1.5.3") + in_level("client") + (
        "[Info   :ItemMarkerProMax] [NB] warmup: phase=Loading examined=224 hosted=1 steps=22 lookups=8 hostSlices=14 "
        "lookupMs=1141.221 lookupMaxMs=146.213 lookupSlow=LG_ResourceContainer_Storage hostMs=19.298 hostMaxMs=6.39 hostSlow=LG_SecurityDoor\n"
        "[Info   :ItemMarkerProMax] [NB] share: local=14 identified=14 steamScope=True roster=4 compatible=1 addressed=1 queued=1 "
        "kinds=ResourcePack=3/3 Consumable=6/6 pickupReplicated=9\n"
    )
    sender = head("1.5.4") + in_level("host") + index_ready + share
    receiver = head("1.5.4") + in_level("client") + index_ready + receive_complete + (
        "[Info   :ItemMarkerProMax] [NB] pending: applied=0 expired=0 local=0\n"
    )
    receiver_no_index = head("1.5.4") + in_level("client") + receive_complete
    receiver_not_ready = head("1.5.4") + in_level("client") + index_not_ready + receive_complete
    index_before_inlevel = head("1.5.4") + index_ready + in_level("host") + share
    receiver_partial = head("1.5.4") + in_level("client") + index_ready + (
        "[Info   :ItemMarkerProMax] [NB] receive: entries=22 applied=1 unresolved=1 duplicate=0 unmarkable=0 items=1 facilities=0 "
        "pickupApplied/Received=1/1 deferred=0 pending=0 pendingApplied=0 pendingExpired=0 pendingLocal=0\n"
    )
    receiver_deferred = head("1.5.4") + in_level("client") + index_ready + (
        "[Info   :ItemMarkerProMax] [NB] receive: entries=22 applied=18 unresolved=0 duplicate=0 unmarkable=0 items=7 facilities=11 "
        "pickupApplied/Received=7/7 deferred=4 pending=4 pendingApplied=0 pendingExpired=0 pendingLocal=0\n"
        "[Info   :ItemMarkerProMax] [NB] pending: applied=4 expired=0 local=0\n"
        "[Info   :ItemMarkerProMax] [NB] pending: applied=4 expired=0 local=0\n"
    )
    receiver_expired = head("1.5.4") + in_level("client") + index_ready + (
        "[Info   :ItemMarkerProMax] [NB] receive: entries=22 applied=18 unresolved=0 duplicate=0 unmarkable=0 items=7 facilities=11 "
        "pickupApplied/Received=7/7 deferred=4 pending=0 pendingApplied=0 pendingExpired=4 pendingLocal=0\n"
        "[Info   :ItemMarkerProMax] [NB] pending: applied=0 expired=4 local=0\n"
    )
    receiver_unresolved_deferred = head("1.5.4") + in_level("client") + index_ready + (
        "[Info   :ItemMarkerProMax] [NB] receive: entries=22 applied=18 unresolved=0 duplicate=0 unmarkable=0 items=7 facilities=11 "
        "pickupApplied/Received=7/7 deferred=4 pending=4 pendingApplied=0 pendingExpired=0 pendingLocal=0\n"
    )
    receiver_pickup_mismatch = head("1.5.4") + in_level("client") + index_ready + (
        "[Info   :ItemMarkerProMax] [NB] receive: entries=22 applied=22 unresolved=0 duplicate=0 unmarkable=0 items=7 facilities=15 "
        "pickupApplied/Received=6/7 deferred=0 pending=0 pendingApplied=0 pendingExpired=0 pendingLocal=0\n"
    )
    sender_not_reached_init = head("1.5.4", "not_reached_init") + in_level("host") + index_ready + share
    sender_out_of_order = head("1.5.4", "out_of_order") + in_level("host") + index_ready + share
    sender_old_rc1 = head("1.5.4", "old_rc1") + in_level("host") + index_ready + share
    sender_foreign_logger = head("1.5.4", "foreign_logger") + in_level("host") + index_ready + share
    sender_reloaded_incomplete = sender + (
        "[Info   :   BepInEx] Loading [ItemMarkerProMax 1.5.4]\n"
        "[Info   :ItemMarkerProMax] Localization: 3 generic texts read from the archived JSON\n"
    )
    sender_155 = head("1.5.6") + in_level("host") + index_ready + share
    receiver_155 = head("1.5.6") + in_level("client") + index_ready + receive_complete + (
        "[Info   :ItemMarkerProMax] [NB] pending: applied=0 expired=0 local=0\n"
    )
    echo_receive = (
        "[Info   :ItemMarkerProMax] [NB] receive: entries=26 applied=0 unresolved=0 duplicate=26 unmarkable=0 items=0 facilities=0 "
        "pickupApplied/Received=0/{received} deferred=0 pending=0 pendingApplied=0 pendingExpired=0 pendingLocal=0\n"
    )
    receiver_155_echo = head("1.5.6") + in_level("client") + index_ready + echo_receive.format(received=10)
    receiver_155_echo_overage = head("1.5.6") + in_level("client") + index_ready + echo_receive.format(received=27)
    receiver_155_mixed_dup = head("1.5.6") + in_level("client") + index_ready + (
        "[Info   :ItemMarkerProMax] [NB] receive: entries=26 applied=1 unresolved=0 duplicate=25 unmarkable=0 items=1 facilities=0 "
        "pickupApplied/Received=0/10 deferred=0 pending=0 pendingApplied=0 pendingExpired=0 pendingLocal=0\n"
    )
    sender_155_rc2_build = head("1.5.6", build=(
        BUILD_154_RC2 + " stack-safe custom-data hooks + marker-side bottom anchor + placement diagnostics"
    )) + in_level("host") + index_ready + share
    sender_155_rc1_build = head("1.5.6", "old_rc1") + in_level("host") + index_ready + share
    sender_155_wrong_suffix = head("1.5.6", build=BUILD_156 + " extra") + in_level("host") + index_ready + share
    sender_155_mixed_loading = head("1.5.6", loading_version="1.5.4") + in_level("host") + index_ready + share
    sender_155_out_of_order = head("1.5.6", "out_of_order") + in_level("host") + index_ready + share
    sender_155_foreign_logger = head("1.5.6", "foreign_logger") + in_level("host") + index_ready + share
    sender_155_not_reached_init = head("1.5.6", "not_reached_init") + in_level("host") + index_ready + share
    sender_155_reloaded_incomplete = sender_155 + (
        "[Info   :   BepInEx] Loading [ItemMarkerProMax 1.5.6]\n"
        "[Info   :ItemMarkerProMax] Localization: 3 generic texts read from the archived JSON\n"
    )
    return {
        "old": old,
        "sender": sender,
        "receiver": receiver,
        "receiver_no_index": receiver_no_index,
        "receiver_not_ready": receiver_not_ready,
        "index_before_inlevel": index_before_inlevel,
        "receiver_partial": receiver_partial,
        "receiver_deferred": receiver_deferred,
        "receiver_expired": receiver_expired,
        "receiver_unresolved_deferred": receiver_unresolved_deferred,
        "receiver_pickup_mismatch": receiver_pickup_mismatch,
        "sender_not_reached_init": sender_not_reached_init,
        "sender_out_of_order": sender_out_of_order,
        "sender_old_rc1": sender_old_rc1,
        "sender_foreign_logger": sender_foreign_logger,
        "sender_reloaded_incomplete": sender_reloaded_incomplete,
        "sender_155": sender_155,
        "receiver_155": receiver_155,
        "receiver_155_echo": receiver_155_echo,
        "receiver_155_echo_overage": receiver_155_echo_overage,
        "receiver_155_mixed_dup": receiver_155_mixed_dup,
        "sender_155_rc2_build": sender_155_rc2_build,
        "sender_155_rc1_build": sender_155_rc1_build,
        "sender_155_wrong_suffix": sender_155_wrong_suffix,
        "sender_155_mixed_loading": sender_155_mixed_loading,
        "sender_155_out_of_order": sender_155_out_of_order,
        "sender_155_foreign_logger": sender_155_foreign_logger,
        "sender_155_not_reached_init": sender_155_not_reached_init,
        "sender_155_reloaded_incomplete": sender_155_reloaded_incomplete,
    }


def run_self_test() -> int:
    fixtures = build_self_test_fixtures()
    by_name = {name: classify_log(name + ".log", text) for name, text in fixtures.items()}
    sender = by_name["sender"]
    receiver = by_name["receiver"]
    appended = classify_log("appended.log", fixtures["sender"] + "[Info   :ItemMarkerProMax] appended line\n")
    legacy_cases = [
        ("old_only", [by_name["old"]], "OLD_BASELINE_NOT_PASS", None),
        ("old_plus_new", [by_name["old"], sender], "FAIL", None),
        ("new_dual_unconfirmed", [sender, receiver], "UNVERIFIED", None),
        ("new_dual_confirmed", [sender, receiver], "PASS", "self-test external pair ref"),
        ("index_before_inlevel_confirmed", [by_name["index_before_inlevel"], receiver], "PASS", "self-test external pair ref"),
        ("single_end", [sender], "UNVERIFIED", "self-test external pair ref"),
        ("same_process_two_paths", [sender, classify_log("sender-copy.log", fixtures["sender"])], "UNVERIFIED", "self-test external pair ref"),
        ("appended_copy", [sender, appended], "UNVERIFIED", "self-test external pair ref"),
        ("missing_index_receiver", [sender, by_name["receiver_no_index"]], "UNVERIFIED", "self-test external pair ref"),
        ("not_ready_receiver", [sender, by_name["receiver_not_ready"]], "UNVERIFIED", "self-test external pair ref"),
        ("partial_1_of_22", [sender, by_name["receiver_partial"]], "UNVERIFIED", "self-test external pair ref"),
        ("deferred_resolved", [sender, by_name["receiver_deferred"]], "PASS", "self-test external pair ref"),
        ("deferred_unresolved", [sender, by_name["receiver_unresolved_deferred"]], "UNVERIFIED", "self-test external pair ref"),
        ("expired_receiver", [sender, by_name["receiver_expired"]], "UNVERIFIED", "self-test external pair ref"),
        ("pickup_mismatch", [sender, by_name["receiver_pickup_mismatch"]], "UNVERIFIED", "self-test external pair ref"),
        ("startup_not_reached_init", [by_name["sender_not_reached_init"], receiver], "UNVERIFIED", "self-test external pair ref"),
        ("startup_out_of_order", [by_name["sender_out_of_order"], receiver], "FAIL", "self-test external pair ref"),
        ("old_rc1_candidate", [by_name["sender_old_rc1"], receiver], "FAIL", "self-test external pair ref"),
        ("startup_foreign_logger", [by_name["sender_foreign_logger"], receiver], "FAIL", "self-test external pair ref"),
        ("prior_cycle_not_credited", [by_name["sender_reloaded_incomplete"], receiver], "UNVERIFIED", "self-test external pair ref"),
        ("correct_rc2_confirmed", [sender, receiver], "PASS", "self-test external pair ref"),
    ]
    current_cases = [
        ("v155_dual_unconfirmed", [by_name["sender_155"], by_name["receiver_155"]], "UNVERIFIED", None),
        ("v155_dual_confirmed", [by_name["sender_155"], by_name["receiver_155"]], "PASS", "self-test external pair ref"),
        ("v155_single_end", [by_name["sender_155"]], "UNVERIFIED", "self-test external pair ref"),
        ("v155_rc2_build_rejected", [by_name["sender_155_rc2_build"], by_name["receiver_155"]], "FAIL", "self-test external pair ref"),
        ("v155_rc1_build_rejected", [by_name["sender_155_rc1_build"], by_name["receiver_155"]], "FAIL", "self-test external pair ref"),
        ("v155_build_suffix_mismatch", [by_name["sender_155_wrong_suffix"], by_name["receiver_155"]], "FAIL", "self-test external pair ref"),
        ("v155_mixed_loading_version", [by_name["sender_155_mixed_loading"], by_name["receiver_155"]], "FAIL", "self-test external pair ref"),
        ("v155_out_of_order", [by_name["sender_155_out_of_order"], by_name["receiver_155"]], "FAIL", "self-test external pair ref"),
        ("v155_foreign_logger", [by_name["sender_155_foreign_logger"], by_name["receiver_155"]], "FAIL", "self-test external pair ref"),
        ("v155_not_reached_init", [by_name["sender_155_not_reached_init"], by_name["receiver_155"]], "UNVERIFIED", "self-test external pair ref"),
        ("v155_prior_cycle_not_credited", [by_name["sender_155_reloaded_incomplete"], by_name["receiver_155"]], "UNVERIFIED", "self-test external pair ref"),
        ("v154_rc2_rejected_as_1_5_5", [sender, receiver], "FAIL", "self-test external pair ref"),
        ("v155_echo_only_not_dual_pass", [by_name["sender_155"], by_name["receiver_155_echo"]], "UNVERIFIED", "self-test external pair ref"),
        ("v155_echo_single_log_not_pass", [by_name["receiver_155_echo"]], "UNVERIFIED", "self-test external pair ref"),
    ]
    failures = []
    for expect_new, cases in ((LEGACY_RC2, legacy_cases), (EXPECTED_NEW, current_cases)):
        for case_name, logs, expected, evidence in cases:
            result = evaluate(logs, expect_new=expect_new, pair_evidence=evidence)
            if result["verdict"] != expected:
                failures.append(f"{case_name}: expected {expected} got {result['verdict']} reasons={result['reasons']}")
            print(f"SELFTEST[{case_name}]={result['verdict']} (synthetic fixture, not real evidence)")

    deferred = by_name["receiver_deferred"]
    if deferred["pending_applied_max"] != 4:
        failures.append(f"deferred pendingAppliedMax expected 4 (cumulative max) got {deferred['pending_applied_max']}")
    rendered = render_text(evaluate([sender, deferred], expect_new=LEGACY_RC2, pair_evidence="self-test external pair ref"))
    if "pendingAppliedMax=4" not in rendered or "pendingAppliedMax=8" in rendered:
        failures.append("deferred summary accumulated cumulative pending fields instead of taking the max")
    for required in ("version=", "startup=", "indexReady=", "indexPeakMs=", "oldWarmup=", "realInLevel=", "share=", "receive=", "deferred=", "pendingAppliedMax="):
        if required not in rendered:
            failures.append("summary missing field " + required)
    echo = by_name["receiver_155_echo"]
    if "pickup_mismatch" in echo["receive_problems"]:
        failures.append("pure duplicate echo still flagged as pickup_mismatch: " + ",".join(echo["receive_problems"]))
    if echo["receive_sample_ok"] or echo["receive_status"] == "PASS":
        failures.append("pure duplicate echo counted as complete receive")
    if echo["receive_applied_total"] != 0:
        failures.append("pure duplicate echo counted applied entries")
    if "pickup_mismatch" not in by_name["receiver_155_echo_overage"]["receive_problems"]:
        failures.append("echo pickup received above entries lost pickup_mismatch")
    if "pickup_mismatch" not in by_name["receiver_155_mixed_dup"]["receive_problems"]:
        failures.append("mixed duplicate batch lost pickup_mismatch")
    print("SELF_TEST=" + ("PASS" if not failures else "FAIL"))
    for failure in failures:
        print("SELFTEST_FAILURE=" + failure)
    return 0 if not failures else 1


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Read-only verifier for ItemMarkerProMax native-index run logs.")
    parser.add_argument("logs", nargs="*", help="BepInEx log files to inspect (read-only)")
    parser.add_argument("--json", action="store_true", help="Print the result as JSON (stdout only)")
    parser.add_argument("--self-test", action="store_true", help="Run in-memory decision-table fixtures (not real evidence)")
    parser.add_argument(
        "--confirmed-pair",
        metavar="REF",
        default=None,
        help="Externally verified same-match dual-end reference; required for PASS because logs alone cannot prove pairing.",
    )
    args = parser.parse_args(argv)

    if args.self_test:
        return run_self_test()
    if not args.logs:
        parser.error("supply at least one log path or --self-test")

    classified = []
    for path_text in args.logs:
        path = Path(path_text)
        try:
            text = path.read_text(encoding="utf-8", errors="replace")
        except OSError as error:
            print(f"VERDICT=FAIL\nEXIT=1\nREASON=unreadable_log:{path_text}:{error}", file=sys.stdout)
            return 1
        classified.append(classify_log(str(path), text))

    result = evaluate(classified, pair_evidence=args.confirmed_pair)
    if args.json:
        print(json.dumps(public_result(result), ensure_ascii=False, indent=2))
    else:
        print(render_text(result))
    return result["exit"]


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
