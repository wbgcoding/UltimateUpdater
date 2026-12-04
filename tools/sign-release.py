"""Signs release artifacts with the release key (ECDSA P-256 over SHA-256).

  sign-release.py --generate [--key PATH]    create the key pair once, print ONLY the public key (PEM)
  sign-release.py --lock [--key PATH]        restrict an existing key file to the current user, prints nothing
  sign-release.py DIST_DIR [--key PATH] [--public-key PEM]
                                             write <asset>.sig for every *.exe and SHA256SUMS.txt in DIST_DIR

The private key lives in the gitignored .signing/release-key.pem next to the repo root and is never
printed, logged or copied anywhere.

Before signing, the public half of the key is compared with the public key built into the app
(ReleaseSignature.ReleasePublicKeyPem, or the PEM file given with --public-key). A release signed with any
other key could never be installed by the app's self-update, so with WU_RELEASE=1 a mismatch (or a built-in
key that cannot be read) stops the signing; without it the mismatch is only a warning, so a trial build
with a throwaway key still passes.

A signature file holds the base64 text of the raw 64 byte IEEE P1363
signature (r then s, 32 bytes each), the format the app's verifier reads.
"""
import argparse
import base64
import os
import re
import subprocess
import sys

from cryptography.exceptions import UnsupportedAlgorithm
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.asymmetric.utils import decode_dss_signature

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_KEY = os.path.join(ROOT, ".signing", "release-key.pem")
PUBLIC_KEY_SOURCE = os.path.join(
    ROOT, "src", "UltimateUpdater", "Services", "SelfUpdate", "ReleaseSignature.cs"
)


def lock(key_path):
    """Drops inherited permissions on the key file and leaves full access to the current user alone."""
    user = os.environ.get("USERNAME")
    if not user:
        print("Cannot tell the current user; the key file was not locked.", file=sys.stderr)
        return 1
    if not os.path.isfile(key_path):
        print("No key file at the given path.", file=sys.stderr)
        return 1

    result = subprocess.run(
        [os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), "System32", "icacls.exe"), key_path, "/inheritance:r", "/grant:r", user + ":F"],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        check=False,
    )
    if result.returncode != 0:
        print("icacls failed; the key file is not locked. Run this tool with --lock to retry.", file=sys.stderr)
        return 1
    return 0


def generate(key_path):
    if os.path.exists(key_path):
        print("A key already exists at that path; refusing to overwrite it.", file=sys.stderr)
        return 1

    os.makedirs(os.path.dirname(key_path), exist_ok=True)
    key = ec.generate_private_key(ec.SECP256R1())
    pem = key.private_bytes(
        serialization.Encoding.PEM,
        serialization.PrivateFormat.PKCS8,
        serialization.NoEncryption(),
    )
    # exclusive create: never replaces a key that appeared meanwhile
    with open(key_path, "xb") as handle:
        handle.write(pem)
    if lock(key_path) != 0:
        return 1

    public = key.public_key().public_bytes(
        serialization.Encoding.PEM, serialization.PublicFormat.SubjectPublicKeyInfo
    )
    sys.stdout.write(public.decode("ascii"))
    return 0


def spki_der(public_key):
    return public_key.public_bytes(
        serialization.Encoding.DER, serialization.PublicFormat.SubjectPublicKeyInfo
    )


def embedded_public_key_der(pem_path=None):
    """SubjectPublicKeyInfo bytes of the key the app trusts, or None when it cannot be read.

    Reads the PEM file given, else the ReleasePublicKeyPem constant of the app source."""
    try:
        if pem_path:
            with open(pem_path, "rb") as handle:
                pem = handle.read()
        else:
            with open(PUBLIC_KEY_SOURCE, encoding="utf-8") as handle:
                text = handle.read()
            declaration = re.search(r'ReleasePublicKeyPem\s*=\s*((?:\s*"[^"]*"\s*\+?)+);', text)
            if not declaration:
                return None
            pem = "".join(re.findall(r'"([^"]*)"', declaration.group(1))).replace("\\n", "\n").encode("ascii")
        public = serialization.load_pem_public_key(pem)
    except (OSError, ValueError, UnicodeError, UnsupportedAlgorithm):
        # UnsupportedAlgorithm: a well-formed key of a kind the library cannot load (an unusual curve).
        # Unreadable either way; the caller reports it in plain words.
        return None
    if not isinstance(public, ec.EllipticCurvePublicKey) or public.curve.name != "secp256r1":
        return None
    return spki_der(public)


def sign_file(key, path):
    with open(path, "rb") as handle:
        data = handle.read()

    r, s = decode_dss_signature(key.sign(data, ec.ECDSA(hashes.SHA256())))
    raw = r.to_bytes(32, "big") + s.to_bytes(32, "big")
    with open(path + ".sig", "w", encoding="ascii", newline="") as handle:
        handle.write(base64.b64encode(raw).decode("ascii") + "\n")


def sign_directory(dist, key_path, public_key_path=None):
    if not os.path.isfile(key_path):
        print("No signing key at the given path.", file=sys.stderr)
        return 1

    with open(key_path, "rb") as handle:
        key = serialization.load_pem_private_key(handle.read(), password=None)
    if not isinstance(key, ec.EllipticCurvePrivateKey) or key.curve.name != "secp256r1":
        print("The signing key is not an ECDSA P-256 key.", file=sys.stderr)
        return 1

    expected = embedded_public_key_der(public_key_path)
    if expected is None or spki_der(key.public_key()) != expected:
        if os.environ.get("WU_RELEASE") == "1":
            print(
                "The signing key does not match the public key built into the app (or that key cannot be read); "
                "a release signed with it could never be installed by the self-update. Nothing was signed.",
                file=sys.stderr,
            )
            return 1
        print(
            "WARNING: the signing key does not match the public key built into the app, so the app will refuse "
            "this build as an update. Fine for a trial build, an error for a release (WU_RELEASE=1).",
            file=sys.stderr,
        )

    targets = sorted(
        name for name in os.listdir(dist)
        if name.lower().endswith(".exe") or name == "SHA256SUMS.txt"
    )
    if not targets:
        print("Nothing to sign in " + dist, file=sys.stderr)
        return 1

    for name in targets:
        sign_file(key, os.path.join(dist, name))
        print("signed " + name)
    return 0


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("dist", nargs="?")
    parser.add_argument("--generate", action="store_true")
    parser.add_argument("--lock", action="store_true")
    parser.add_argument("--key", default=DEFAULT_KEY)
    parser.add_argument("--public-key", default=None)
    args = parser.parse_args()

    if args.generate:
        return generate(args.key)
    if args.lock:
        return lock(args.key)
    if not args.dist:
        parser.error("a dist folder is needed")
    return sign_directory(args.dist, args.key, args.public_key)


if __name__ == "__main__":
    sys.exit(main())
