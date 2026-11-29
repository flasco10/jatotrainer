"""Atomic draft persistence for Pack maker and Marathon maker."""
import json
import os
import tempfile


def draft_path(config_path, kind):
    """Return the draft file path stored alongside `config_path`."""
    directory = os.path.dirname(os.path.abspath(config_path))
    return os.path.join(directory, f".jatotrainer_{kind}_draft.json")


def save_draft(path, data):
    """Atomically write `data` as JSON to `path`."""
    directory = os.path.dirname(os.path.abspath(path))
    os.makedirs(directory, exist_ok=True)
    fd, temporary = tempfile.mkstemp(prefix=".jato-draft-", suffix=".json", dir=directory)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as handle:
            json.dump(data, handle)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(temporary, path)
    finally:
        if os.path.exists(temporary):
            try:
                os.unlink(temporary)
            except OSError:
                pass


def load_draft(path):
    """Return parsed draft dict if valid and containing an entries list, else None."""
    try:
        with open(path, "r", encoding="utf-8") as handle:
            data = json.load(handle)
    except Exception:
        return None
    if not isinstance(data, dict) or not isinstance(data.get("entries"), list):
        return None
    return data


def clear_draft(path):
    """Delete a saved draft file if present."""
    try:
        os.unlink(path)
    except OSError:
        pass


def draft_summary(data, item_word="charts"):
    """Human-readable summary such as 'My Pack (3 charts)' or 'Untitled (1 song)'."""
    name = str((data or {}).get("name") or "").strip() or "Untitled"
    count = len((data or {}).get("entries") or ())
    singular = item_word[:-1] if item_word.endswith("s") and len(item_word) > 1 else item_word
    unit = singular if count == 1 else item_word
    return f"{name} ({count} {unit})"
