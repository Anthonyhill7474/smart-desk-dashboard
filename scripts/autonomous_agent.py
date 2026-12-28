
import argparse
import json
import re
import subprocess
import sys
import time
from pathlib import Path
from verification import verify_feature, commit_feature


ROOT = Path(__file__).resolve().parents[1]

AGENT_DIR = ROOT / ".agent"
PROMPT_DIR = AGENT_DIR / "prompts"

FEATURE_FILE = AGENT_DIR / "feature_list.json"
PROGRESS_FILE = AGENT_DIR / "progress.md"

INITIALIZER_PROMPT = PROMPT_DIR / "initializer.md"
CODING_PROMPT = PROMPT_DIR / "coding.md"

VALID_STATUSES = {
    "pending",
    "ready",
    "complete",
    "blocked"
}


def run_git(*args):
    result = subprocess.run(
        ["git", *args],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=True
    )

    return result.stdout.strip()


def require_clean_repository():
    status = run_git("status", "--porcelain")

    if status:
        raise RuntimeError(
            "The repository contains uncommitted changes.\n"
            "Review and commit your changes before starting."
        )

    run_git("rev-parse", "--verify", "HEAD")


def load_features():
    if not FEATURE_FILE.exists():
        raise RuntimeError("Feature list does not exist.")

    features = json.loads(FEATURE_FILE.read_text())

    validate_features(features)

    return features


def validate_features(features):
    if not isinstance(features, list) or not features:
        raise RuntimeError(
            "Feature list must be a non-empty JSON array."
        )

    required_fields = {
        "id",
        "name",
        "description",
        "dependencies",
        "acceptanceCriteria",
        "status"
    }

    seen_ids = set()

    for feature in features:
        if not isinstance(feature, dict):
            raise RuntimeError("Invalid feature object.")

        if not required_fields.issubset(feature):
            raise RuntimeError(
                "Feature is missing required fields."
            )

        feature_id = feature["id"]

        if not isinstance(feature_id, str) or not re.fullmatch(
            r"F\d{3}", feature_id
        ):
            raise RuntimeError(
                f"Invalid feature ID: {feature_id}"
            )

        if feature_id in seen_ids:
            raise RuntimeError(
                f"Duplicate feature ID: {feature_id}"
            )

        seen_ids.add(feature_id)

        for field in ("name", "description"):
            value = feature[field]

            if not isinstance(value, str) or not value.strip():
                raise RuntimeError(
                    f"Invalid {field} for {feature_id}"
                )

        if feature["status"] not in VALID_STATUSES:
            raise RuntimeError(
                f"Invalid status for {feature_id}"
            )

        dependencies = feature["dependencies"]

        if not isinstance(dependencies, list) or not all(
            isinstance(item, str) for item in dependencies
        ):
            raise RuntimeError(
                f"Invalid dependencies for {feature_id}"
            )

        criteria = feature["acceptanceCriteria"]

        if not isinstance(criteria, list) or not criteria:
            raise RuntimeError(
                f"Missing acceptance criteria for {feature_id}"
            )

        if not all(
            isinstance(item, str) and item.strip()
            for item in criteria
        ):
            raise RuntimeError(
                f"Invalid acceptance criteria for {feature_id}"
            )

    for feature in features:
        for dependency in feature["dependencies"]:
            if dependency not in seen_ids:
                raise RuntimeError(
                    f"{feature['id']} has unknown dependency: "
                    f"{dependency}"
                )

    validate_dependency_graph(features)


def validate_dependency_graph(features):
    remaining = {
        feature["id"]: set(feature["dependencies"])
        for feature in features
    }

    resolved = set()

    while remaining:
        ready = [
            feature_id
            for feature_id, dependencies in remaining.items()
            if dependencies.issubset(resolved)
        ]

        if not ready:
            raise RuntimeError(
                "Circular feature dependencies detected."
            )

        for feature_id in ready:
            resolved.add(feature_id)
            del remaining[feature_id]


def get_next_feature(features):
    completed = {
        feature["id"]
        for feature in features
        if feature["status"] == "complete"
    }

    for feature in features:
        if feature["status"] != "pending":
            continue

        if set(feature["dependencies"]).issubset(completed):
            return feature

    return None


def print_progress(features):
    total = len(features)

    completed = sum(
        feature["status"] == "complete"
        for feature in features
    )

    pending = sum(
        feature["status"] == "pending"
        for feature in features
    )

    blocked = sum(
        feature["status"] == "blocked"
        for feature in features
    )

    percentage = completed / total * 100

    print("\n--- Project Progress ---")
    print(f"Completed: {completed}/{total}")
    print(f"Pending:   {pending}")
    print(f"Blocked:   {blocked}")
    print(f"Progress:  {percentage:.1f}%")
    print("------------------------\n")


def run_agent(prompt, args):
    command = [
        "codex",
        "exec",
        "-m",
        args.model,
        "--effort",
        args.effort,
        "--sandbox",
        "workspace-write",
        "-c",
        'approval_policy="never"',
        prompt
    ]

    print(f"Model: {args.model}")
    print(f"Reasoning effort: {args.effort}")
    print(f"Timeout: {args.timeout} seconds")

    try:
        result = subprocess.run(
            command,
            cwd=ROOT,
            timeout=args.timeout
        )

        if result.returncode != 0:
            print(
                f"\nCodex exited with code "
                f"{result.returncode}."
            )

            return False

        return True

    except subprocess.TimeoutExpired:
        print("\nAgent session timed out.")
        return False

    except FileNotFoundError:
        print("\nCodex CLI was not found.")
        print("Verify Codex is installed and on PATH.")
        return False


def validate_session_changes(before, after, assigned_id):
    if len(before) != len(after):
        raise RuntimeError(
            "Agent changed the number of features."
        )

    for old_feature, new_feature in zip(before, after):
        old_fields = {
            key: value
            for key, value in old_feature.items()
            if key != "status"
        }

        new_fields = {
            key: value
            for key, value in new_feature.items()
            if key != "status"
        }

        if old_fields != new_fields:
            raise RuntimeError(
                "Agent modified feature definitions "
                "or feature ordering."
            )

        if old_feature["id"] != assigned_id:
            if old_feature["status"] != new_feature["status"]:
                raise RuntimeError(
                    "Agent changed an unassigned feature."
                )


def protected_files_snapshot():
    paths = [
        ROOT / "AGENTS.md",
        ROOT / "docs" / "PROJECT_SPEC.md",
        ROOT / "scripts" / "verification.py",
        INITIALIZER_PROMPT,
        CODING_PROMPT,
        Path(__file__).resolve()
    ]

    return {
        path: path.read_bytes()
        for path in paths
    }


def verify_protected_files(snapshot):
    for path, original_content in snapshot.items():
        if not path.exists():
            raise RuntimeError(
                f"Agent deleted protected file: {path.name}"
            )

        if path.read_bytes() != original_content:
            raise RuntimeError(
                f"Agent modified protected file: {path.name}"
            )


def initialise_project(args):
    if FEATURE_FILE.exists() or PROGRESS_FILE.exists():
        raise RuntimeError(
            "Initialisation files already exist.\n"
            "Review the existing files instead of "
            "overwriting them."
        )

    print("\n=== Initializer Agent ===\n")

    snapshot = protected_files_snapshot()

    prompt = INITIALIZER_PROMPT.read_text()

    success = run_agent(prompt, args)

    verify_protected_files(snapshot)

    if not success:
        raise RuntimeError(
            "Initialisation failed. Review any changes."
        )

    features = load_features()

    if not PROGRESS_FILE.exists():
        raise RuntimeError(
            "Initializer did not create progress.md."
        )

    if not PROGRESS_FILE.read_text().strip():
        raise RuntimeError(
            "Initializer created an empty progress document."
        )

    if any(
        feature["status"] != "pending"
        for feature in features
    ):
        raise RuntimeError(
            "All initial features must be pending."
        )

    print_progress(features)

    print("Initialisation complete.")
    print("Review feature_list.json and progress.md.")
    print("No coding sessions have been started.")
    print("Review and commit the generated plan.")



def run_coding_sessions(args):
    if not FEATURE_FILE.exists():
        raise RuntimeError(
            "Run the initializer first using --init."
        )

    if not PROGRESS_FILE.exists():
        raise RuntimeError("Progress document is missing.")

    for iteration in range(1, args.max_iterations + 1):
        features_before = load_features()

        if any(
            item["status"] == "ready"
            for item in features_before
        ):
            raise RuntimeError(
                "An unfinished verification handoff exists. "
                "Review the feature before continuing."
            )

        head_before = run_git("rev-parse", "HEAD")
        branch_before = run_git(
            "symbolic-ref", "--short", "HEAD"
        )

        print_progress(features_before)

        feature = get_next_feature(features_before)

        if feature is None:
            print("No eligible pending features remain.")
            return

        feature_id = feature["id"]

        print(
            f"=== Session {iteration}/{args.max_iterations} ==="
        )

        print(f"Feature: {feature_id} - {feature['name']}")

        snapshot = protected_files_snapshot()

        previous_progress = PROGRESS_FILE.read_text()

        prompt = (
            CODING_PROMPT.read_text()
            + "\n\n## Session Assignment\n\n"
            + f"Implement feature {feature_id} only.\n"
            + "Set status to ready when implementation "
            + "is ready for independent verification.\n"
            + "Only the harness may set status to complete."
        )

        success = run_agent(prompt, args)

        verify_protected_files(snapshot)

        if not success:
            raise RuntimeError(
                "Agent execution failed. "
                "Review the working tree before resuming."
            )

        if run_git("rev-parse", "HEAD") != head_before:
            raise RuntimeError(
                "Agent unexpectedly changed Git HEAD."
            )

        if run_git(
            "symbolic-ref", "--short", "HEAD"
        ) != branch_before:
            raise RuntimeError(
                "Agent unexpectedly changed branches."
            )

        features_after = load_features()

        validate_session_changes(
            features_before,
            features_after,
            feature_id
        )

        updated_progress = PROGRESS_FILE.read_text()

        if (
            not updated_progress.startswith(previous_progress)
            or len(updated_progress) <= len(previous_progress)
        ):
            raise RuntimeError(
                "Agent did not append a valid progress entry."
            )

        updated_feature = next(
            item
            for item in features_after
            if item["id"] == feature_id
        )

        if updated_feature["status"] == "blocked":
            print(f"Feature {feature_id} is blocked.")
            print("Review progress.md before continuing.")
            return

        if updated_feature["status"] == "complete":
            raise RuntimeError(
                "Agent marked the feature complete. "
                "Only the harness may do this."
            )

        if updated_feature["status"] != "ready":
            print("Feature is not ready for verification.")
            return

        print(
            f"\nFeature {feature_id} ready for verification."
        )

        # Create an in-memory prospective completed state.
        verification_features = json.loads(
            json.dumps(features_after)
        )

        candidate = next(
            item
            for item in verification_features
            if item["id"] == feature_id
        )

        candidate["status"] = "complete"

        try:
            checks = verify_feature(verification_features)

            verify_protected_files(snapshot)

            if load_features() != features_after:
                raise RuntimeError(
                    "Feature plan changed during verification."
                )

        except Exception as error:
            updated_feature["status"] = "pending"

            FEATURE_FILE.write_text(
                json.dumps(
                    features_after,
                    indent=2,
                    ensure_ascii=False
                ) + "\n"
            )

            with PROGRESS_FILE.open("a") as progress:
                progress.write(
                    f"\n### Independent verification: "
                    f"{feature_id}\n"
                    "- Result: FAILED\n"
                    f"- Reason: {error}\n"
                    "- Feature returned to pending.\n"
                )

            raise RuntimeError(
                "Independent verification failed. "
                "No commit created."
            ) from error

        # Only the harness marks a feature complete.
        updated_feature["status"] = "complete"

        FEATURE_FILE.write_text(
            json.dumps(
                features_after,
                indent=2,
                ensure_ascii=False
            ) + "\n"
        )

        with PROGRESS_FILE.open("a") as progress:
            progress.write(
                f"\n### Independent verification: "
                f"{feature_id}\n"
                "- Result: PASSED\n"
            )

            for check in checks:
                progress.write(f"- Passed: `{check}`\n")

        if args.autocommit:
            commit_feature(
                updated_feature,
                head_before
            )

        print(f"\nFeature {feature_id} verified successfully.")

        if iteration < args.max_iterations:
            print("Starting next session in three seconds...")
            time.sleep(3)

    print_progress(load_features())

    print("Iteration limit reached.")



def main():
    parser = argparse.ArgumentParser(
        description="Smart Desk Dashboard Autonomous Agent"
    )

    parser.add_argument(
        "--init",
        action="store_true",
        help="Generate the initial development plan."
    )

    parser.add_argument(
        "--max-iterations",
        type=int,
        default=1,
        help="Maximum coding sessions. Default: 1."
    )

    parser.add_argument(
        "--model",
        default="gpt-6.2-sol",
        help="Codex model to use."
    )

    parser.add_argument(
        "--effort",
        default="medium",
        help="Model reasoning effort."
    )

    parser.add_argument(
        "--timeout",
        type=int,
        default=1800,
        help="Maximum seconds per session. Default: 1800."
    )

    parser.add_argument(
    "--autocommit",
    action="store_true",
    help="Commit each verified feature automatically."
    )

    args = parser.parse_args()

    if args.max_iterations < 1:
        parser.error("--max-iterations must be at least 1.")

    if args.timeout < 1:
        parser.error("--timeout must be positive.")

    if (
        not args.init
        and args.max_iterations > 1
        and not args.autocommit
    ):
        parser.error(
            "Multiple iterations require --autocommit."
        )

    try:
        require_clean_repository()

        print("Smart Desk Dashboard Autonomous Agent")
        print(f"Project directory: {ROOT}")

        if args.init:
            initialise_project(args)
        else:
            run_coding_sessions(args)

        print("\nRun finished.")
        print("Review changes using git status and git diff.")

        return 0

    except KeyboardInterrupt:
        print("\nAgent run interrupted.")
        print("Review partial changes before restarting.")

        return 130

    except (
        RuntimeError,
        OSError,
        ValueError,
        subprocess.CalledProcessError
    ) as error:
        print(f"\nERROR: {error}", file=sys.stderr)

        return 1


if __name__ == "__main__":
    sys.exit(main())
