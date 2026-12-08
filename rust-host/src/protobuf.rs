pub const WIRE_VARINT: u32 = 0;
pub const WIRE_FIXED64: u32 = 1;
pub const WIRE_LENGTH_DELIMITED: u32 = 2;
pub const WIRE_FIXED32: u32 = 5;

/// Zero-allocation Protocol Buffers wire-format reader mirroring `Core/ProtobufReader.cs`.
pub struct ProtobufReader<'a> {
    buffer: &'a [u8],
    pos: usize,
}

impl<'a> ProtobufReader<'a> {
    pub fn new(buffer: &'a [u8]) -> Self {
        Self { buffer, pos: 0 }
    }

    pub fn try_read_tag(&mut self) -> Option<(u32, u32)> {
        let tag = self.try_read_varint()?;
        if tag == 0 {
            return None;
        }
        let field_number = (tag >> 3) as u32;
        let wire_type = (tag & 0x7) as u32;
        if field_number == 0 {
            return None;
        }
        Some((field_number, wire_type))
    }

    pub fn try_read_varint(&mut self) -> Option<u64> {
        let mut value = 0u64;
        let mut shift = 0u32;
        while self.pos < self.buffer.len() && shift < 64 {
            let b = self.buffer[self.pos];
            self.pos += 1;
            value |= ((b & 0x7F) as u64) << shift;
            if (b & 0x80) == 0 {
                return Some(value);
            }
            shift += 7;
        }

        // 10th byte for negative i64 / u64::MAX
        if shift == 63 && self.pos < self.buffer.len() {
            let b = self.buffer[self.pos];
            self.pos += 1;
            value |= ((b & 0x01) as u64) << 63;
            if (b & 0x80) == 0 {
                return Some(value);
            }
        }

        None
    }

    pub fn try_read_i64(&mut self) -> Option<i64> {
        self.try_read_varint().map(|u| u as i64)
    }

    pub fn try_read_length_delimited(&mut self) -> Option<&'a [u8]> {
        let len64 = self.try_read_varint()?;
        let remaining = (self.buffer.len() - self.pos) as u64;
        if len64 > remaining {
            self.pos = self.buffer.len();
            return None;
        }
        let len = len64 as usize;
        let slice = &self.buffer[self.pos..self.pos + len];
        self.pos += len;
        Some(slice)
    }

    pub fn try_read_string(&mut self) -> Option<String> {
        let slice = self.try_read_length_delimited()?;
        if slice.is_empty() {
            Some(String::new())
        } else {
            Some(String::from_utf8_lossy(slice).into_owned())
        }
    }

    pub fn try_skip(&mut self, wire_type: u32) -> bool {
        match wire_type {
            WIRE_VARINT => self.try_read_varint().is_some(),
            WIRE_FIXED64 => {
                if self.buffer.len() - self.pos < 8 {
                    self.pos = self.buffer.len();
                    false
                } else {
                    self.pos += 8;
                    true
                }
            }
            WIRE_LENGTH_DELIMITED => self.try_read_length_delimited().is_some(),
            WIRE_FIXED32 => {
                if self.buffer.len() - self.pos < 4 {
                    self.pos = self.buffer.len();
                    false
                } else {
                    self.pos += 4;
                    true
                }
            }
            _ => {
                self.pos = self.buffer.len();
                false
            }
        }
    }

    #[allow(dead_code)]
    pub fn try_read_timestamp_ms(message: &[u8]) -> Option<i64> {
        let mut seconds = 0i64;
        let mut nanos = 0i64;
        let mut r = ProtobufReader::new(message);
        while let Some((field, wt)) = r.try_read_tag() {
            if field == 1 && wt == WIRE_VARINT {
                if let Some(s) = r.try_read_i64() {
                    seconds = s;
                }
            } else if field == 2 && wt == WIRE_VARINT {
                if let Some(n) = r.try_read_i64() {
                    nanos = n;
                }
            } else if !r.try_skip(wt) {
                break;
            }
        }
        if seconds <= 0 {
            return None;
        }
        Some(seconds.saturating_mul(1000) + nanos / 1_000_000)
    }

    pub fn try_read_duration_ms(message: &[u8]) -> Option<i64> {
        let mut seconds = 0i64;
        let mut nanos = 0i64;
        let mut r = ProtobufReader::new(message);
        while let Some((field, wt)) = r.try_read_tag() {
            if field == 1 && wt == WIRE_VARINT {
                if let Some(s) = r.try_read_i64() {
                    seconds = s;
                }
            } else if field == 2 && wt == WIRE_VARINT {
                if let Some(n) = r.try_read_i64() {
                    nanos = n;
                }
            } else if !r.try_skip(wt) {
                break;
            }
        }
        if seconds < 0 || nanos < 0 || (seconds == 0 && nanos == 0) {
            return None;
        }
        let ms = seconds.saturating_mul(1000) + (nanos + 500_000) / 1_000_000;
        (ms > 0).then_some(ms)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_varints_strings_durations_and_handles_truncation() {
        // field 1 varint 150 (0x08 0x96 0x01), field 2 string "hi" (0x12 0x02 'h' 'i')
        let data = [0x08u8, 0x96, 0x01, 0x12, 0x02, b'h', b'i'];
        let mut r = ProtobufReader::new(&data);
        assert_eq!(r.try_read_tag(), Some((1, WIRE_VARINT)));
        assert_eq!(r.try_read_i64(), Some(150));
        assert_eq!(r.try_read_tag(), Some((2, WIRE_LENGTH_DELIMITED)));
        assert_eq!(r.try_read_string().as_deref(), Some("hi"));
        assert_eq!(r.try_read_tag(), None);

        // Duration: 2s + 1_500_000ns -> 2002 ms
        let dur_valid = [0x08u8, 0x02, 0x10, 0xE0, 0xC6, 0x5B];
        assert_eq!(ProtobufReader::try_read_duration_ms(&dur_valid), Some(2002));

        // Truncated length-delimited field should gracefully yield None
        let bad = [0x12u8, 0x20, b'a', b'b'];
        let mut rb = ProtobufReader::new(&bad);
        assert_eq!(rb.try_read_tag(), Some((2, WIRE_LENGTH_DELIMITED)));
        assert_eq!(rb.try_read_string(), None);
    }
}
