# Crystal policy prototype

Dependency-free Rust library with unsafe code forbidden. It contains bounded configuration-size and theme identifier validation, with unit tests.

Run: cargo test --manifest-path native/crystal-policy/Cargo.toml

This is a standalone experimental component, not linked into the C# runtime or installer. Do not claim runtime security or memory improvements from it. Benchmark before adding an interop boundary. A recovery watchdog needs independent Windows process-lifetime, session and restoration tests before integration.
