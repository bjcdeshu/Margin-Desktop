# Security Policy

## Local-First Security Boundaries

- **Zero Plaintext Credentials**: All provider API keys, sensitive custom headers, and token-bearing endpoints are encrypted at rest with Windows DPAPI (`DataProtectionScope::CurrentUser`).
- **Encrypted Disk Cache**: Persisted L2 translation cache uses opaque hashed identifiers and DPAPI-encrypted payloads — never raw plaintext source/translation dumps.
- **Explicit Vision Consent**: Local OCR (`PP-OCRv6` / `Windows.Media.Ocr`) stays 100% offline. Screenshots are only sent to a multimodal Vision LLM when the user explicitly clicks **视觉精翻** (or explicitly enables opt-in fallback).
- **Safe Input Replacement**: Triple-Space and `Alt+I` verify editable focus, typing/IME witness, and foreground window identity before committing an undo-preserving paste, and strictly exclude password fields, password managers, terminals, and sensitive buffers.
- **WebView2 Isolation**: Embedded UI assets are served exclusively from a static allowlisted `margin://app/` custom protocol with strict CSP, disabled remote navigation/downloads, and masked credentials (Studio never receives decrypted API keys).
- **Native Messaging Allowlist**: Optional Chrome Native Messaging accepts connections only from the pinned Margin extension origin and defaults to secret-free sync unless explicitly approved.

## Reporting a Vulnerability

Please report security issues privately via GitHub Security Advisories on `bjcdeshu/Margin-Desktop`.
