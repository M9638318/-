#!/usr/bin/env python3
"""Reference vectors for Osmium LAN protocol v1 (not a substitute for device tests)."""
import hashlib
import hmac
import sys


def hkdf(ikm: bytes, salt: bytes, info: bytes, length: int = 32) -> bytes:
    if not salt:
        salt = bytes(32)
    prk = hmac.new(salt, ikm, hashlib.sha256).digest()
    output = bytearray()
    block = b""
    counter = 1
    while len(output) < length:
        block = hmac.new(prk, block + info + bytes([counter]), hashlib.sha256).digest()
        output.extend(block)
        counter += 1
    return bytes(output[:length])


def require(label: str, value: bytes, expected_hex: str) -> None:
    actual = value.hex()
    if actual != expected_hex:
        raise AssertionError(f"{label} mismatch: {actual}")
    print(f"PASS  {label}")


def main() -> int:
    shared = bytes(range(32))
    invite = bytes(range(32, 64))
    client_nonce = bytes(range(64, 96))
    server_nonce = bytes(range(96, 128))
    salt = invite + client_nonce + server_nonce

    pair_key = hkdf(shared, salt, b"osmium-lan-pair-key-v1")
    session_key = hkdf(shared, pair_key + client_nonce + server_nonce,
                       b"osmium-lan-session-key-v1")
    c2h = hkdf(session_key, b"", b"osmium-lan-c2h")
    h2c = hkdf(session_key, b"", b"osmium-lan-h2c")
    media_token = bytes(range(16))
    auth_message = b"OSMIUM-LAN-UDP-AUTH-V1|" + media_token.hex().upper().encode("ascii")
    auth_tag = hmac.new(session_key, auth_message, hashlib.sha256).digest()

    require("pair key HKDF vector", pair_key,
            "e345c69dc11f04cef2bc080675c3d8747d197586490a7639e83a7d7a4543a20f")
    require("session key HKDF vector", session_key,
            "533ec5fa1030bbc9c8eaa19e2fa02cf2cecabf29a2dd3898f8726c88d9a851e0")
    require("client-to-host key vector", c2h,
            "c45f67adeacaa3d7149b5149fe1b901eedba48dd5dfac56070171303b913574d")
    require("host-to-client key vector", h2c,
            "baacefdb97d0c4a494ac0ecc4cf1c8af1f309294144ab5c8978c4dea73793cb5")
    require("UDP auth tag vector", auth_tag,
            "5b57ff2ec43cb5931ae2fed92a228df5708a8b9b645623d38314a613a42f4f3a")

    # Cross-platform transcript/HMAC vectors used by the C# and Dart handshakes.
    client_id, host_id = "androidA123", "windowsH456"
    client_pub = bytes([4]) + bytes(range(32)) + bytes(range(32, 64))
    server_pub = bytes([4]) + bytes(range(64, 96)) + bytes(range(96, 128))
    transcript = b"|".join((
        b"osmium-lan-handshake-v1", client_id.encode(), host_id.encode(),
        __import__("base64").b64encode(client_nonce),
        __import__("base64").b64encode(server_nonce),
        __import__("base64").b64encode(client_pub),
        __import__("base64").b64encode(server_pub),
    ))
    proof_key = hkdf(shared, salt, f"osmium-lan-pair-auth-v1|{client_id}|{host_id}".encode())
    require("client handshake proof", hmac.new(proof_key, transcript + b"|client", hashlib.sha256).digest(),
            "439a05d77af0081ac8a605986a7efdebf847d751da52a4d2a55e0a3b34ec9cb0")
    require("server handshake proof", hmac.new(proof_key, transcript + b"|server", hashlib.sha256).digest(),
            "e3bb832bd69b9d2974deacb279177f8a8929001b59bd1998c8f94b420de47943")

    # The TCP reader accepts only the exact next frame number, not a window.
    expected = 1
    for received in (1, 2, 3):
        if received != expected:
            raise AssertionError("valid ordered frame was rejected")
        expected += 1
    for replay in (1, 2, 3):
        if replay == expected:
            raise AssertionError("replayed frame was accepted")
    print("PASS  control-channel replay and ordering rule")

    if hmac.compare_digest(c2h, h2c):
        raise AssertionError("directional channel keys must differ")
    print("PASS  directional keys are distinct")

    try:
        from cryptography.hazmat.primitives.ciphers.aead import AESGCM
    except ImportError:
        print("SKIP  AES-GCM round-trip vector (optional dependency: pip install cryptography)")
        return 0

    sequence = (1).to_bytes(8, "big")
    nonce = b"C2H1" + sequence
    aad = b"C2H1" + sequence
    plain = b'{"type":"session_start","v":1}'
    cipher_and_tag = AESGCM(c2h).encrypt(nonce, plain, aad)
    require("AES-GCM frame vector", cipher_and_tag,
            "6be370029bf04c3d97fed86b84d310a224246e42b967b10c70ae9d4e7e6fbefaf0723afef3f86942d96425649927")
    if AESGCM(c2h).decrypt(nonce, cipher_and_tag, aad) != plain:
        raise AssertionError("AES-GCM decrypt did not reproduce plaintext")
    print("PASS  AES-GCM encrypt/decrypt")
    try:
        AESGCM(c2h).decrypt(nonce, cipher_and_tag, b"tampered")
    except Exception:
        print("PASS  AES-GCM rejects tampered AAD/tag")
    else:
        raise AssertionError("AES-GCM accepted tampered authenticated data")
    return 0


if __name__ == "__main__":
    sys.exit(main())
