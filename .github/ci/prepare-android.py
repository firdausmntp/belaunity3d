import gzip
import json
import os
from pathlib import Path
import re

required_secrets = (
    "UNITY_LICENSE",
    "UNITY_EMAIL",
    "UNITY_PASSWORD",
    "VUFORIA_APP_LICENSE_KEY",
)
missing = [name for name in required_secrets if not os.environ.get(name, "").strip()]
if missing:
    raise SystemExit("Missing GitHub Actions secrets: " + ", ".join(missing))

package = Path("Packages/com.ptc.vuforia.engine-11.4.4.tgz")
if not package.is_file():
    raise SystemExit("Vuforia package missing from checkout. Commit it using Git LFS.")
try:
    with gzip.open(package, "rb") as archive:
        archive.read(1)
except (OSError, EOFError):
    raise SystemExit("Vuforia package is not a gzip archive. Check that Git LFS fetched it.")

configuration = Path(".github/ci/VuforiaConfiguration.asset.example").read_text(encoding="utf-8")
key = json.dumps(os.environ["VUFORIA_APP_LICENSE_KEY"].strip())
configuration, replaced = re.subn(
    r"^([ \t]*vuforiaLicenseKey:)[ \t]*$",
    lambda match: f"{match.group(1)} {key}",
    configuration,
    flags=re.MULTILINE,
)
if replaced != 1:
    raise SystemExit("Expected one empty vuforiaLicenseKey in the CI template.")
Path("Assets/Resources/VuforiaConfiguration.asset").write_text(configuration, encoding="utf-8")

settings = Path("ProjectSettings/ProjectSettings.asset")
contents = settings.read_text(encoding="utf-8")
updated, replaced = re.subn(
    r"^([ \t]*AndroidMinSdkVersion:)[ \t]*(\d+)[ \t]*$",
    lambda match: f"{match.group(1)} {max(29, int(match.group(2)))}",
    contents,
    flags=re.MULTILINE,
)
if replaced != 1:
    raise SystemExit("Could not locate exactly one AndroidMinSdkVersion in Player Settings.")
if updated != contents:
    settings.write_text(updated, encoding="utf-8")
