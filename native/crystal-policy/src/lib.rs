#![forbid(unsafe_code)]
//! Pure policy primitives; no filesystem writes or Windows privileges.

pub const MAX_CONFIG_BYTES: u64 = 1_048_576;

pub fn config_size_allowed(bytes: u64) -> bool {
    bytes > 0 && bytes <= MAX_CONFIG_BYTES
}

/// A theme identifier is data, never a filesystem path or command.
pub fn theme_id_allowed(id: &str) -> bool {
    !id.is_empty() && id.len() <= 64 &&
        id.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'-' || b == b'_')
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn size_boundaries() {
        assert!(!config_size_allowed(0));
        assert!(config_size_allowed(1));
        assert!(config_size_allowed(MAX_CONFIG_BYTES));
        assert!(!config_size_allowed(MAX_CONFIG_BYTES + 1));
        assert!(!config_size_allowed(u64::MAX));
    }
    #[test]
    fn identifiers() {
        assert!(theme_id_allowed("crystal-dark_1"));
        for invalid in ["", "../x", "a/b", "a\\b", "a:b", "a b", "é", "a\0b"] {
            assert!(!theme_id_allowed(invalid));
        }
        assert!(!theme_id_allowed(&"a".repeat(65)));
    }
}
