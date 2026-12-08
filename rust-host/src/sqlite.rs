use std::ffi::{c_char, c_int, c_void, CString};
use std::path::Path;
use std::sync::OnceLock;
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};

pub const SQLITE_OK: c_int = 0;
pub const SQLITE_ROW: c_int = 100;
pub const SQLITE_DONE: c_int = 101;

pub const SQLITE_OPEN_READONLY: c_int = 0x0000_0001;
pub const SQLITE_OPEN_READWRITE: c_int = 0x0000_0002;
pub const SQLITE_OPEN_CREATE: c_int = 0x0000_0004;
pub const SQLITE_OPEN_URI: c_int = 0x0000_0040;
pub const SQLITE_OPEN_NOMUTEX: c_int = 0x0000_8000;

const SQLITE_TRANSIENT: isize = -1;

struct WinSqliteApi {
    open_v2: unsafe extern "C" fn(*const c_char, *mut *mut c_void, c_int, *const c_char) -> c_int,
    close_v2: unsafe extern "C" fn(*mut c_void) -> c_int,
    busy_timeout: unsafe extern "C" fn(*mut c_void, c_int) -> c_int,
    prepare_v2:
        unsafe extern "C" fn(*mut c_void, *const c_char, c_int, *mut *mut c_void, *mut *const c_char) -> c_int,
    step: unsafe extern "C" fn(*mut c_void) -> c_int,
    finalize: unsafe extern "C" fn(*mut c_void) -> c_int,
    exec: unsafe extern "C" fn(
        *mut c_void,
        *const c_char,
        *const c_void,
        *mut c_void,
        *mut *mut c_char,
    ) -> c_int,
    free: unsafe extern "C" fn(*mut c_void),
    column_int64: unsafe extern "C" fn(*mut c_void, c_int) -> i64,
    column_text: unsafe extern "C" fn(*mut c_void, c_int) -> *const u8,
    column_blob: unsafe extern "C" fn(*mut c_void, c_int) -> *const u8,
    column_bytes: unsafe extern "C" fn(*mut c_void, c_int) -> c_int,
    #[allow(dead_code)]
    bind_int64: unsafe extern "C" fn(*mut c_void, c_int, i64) -> c_int,
    #[allow(dead_code)]
    bind_text: unsafe extern "C" fn(*mut c_void, c_int, *const c_char, c_int, isize) -> c_int,
    #[allow(dead_code)]
    bind_blob: unsafe extern "C" fn(*mut c_void, c_int, *const c_void, c_int, isize) -> c_int,
    errmsg: unsafe extern "C" fn(*mut c_void) -> *const c_char,
}

unsafe fn load_sym<T>(module: *mut c_void, name: &[u8]) -> Option<T> {
    let proc = GetProcAddress(module, name.as_ptr())?;
    Some(std::mem::transmute_copy(&proc))
}

fn api() -> Option<&'static WinSqliteApi> {
    static API: OnceLock<Option<WinSqliteApi>> = OnceLock::new();
    API.get_or_init(|| unsafe {
        let dll: Vec<u16> = "winsqlite3.dll\0".encode_utf16().collect();
        let module = LoadLibraryW(dll.as_ptr());
        if module.is_null() {
            return None;
        }
        Some(WinSqliteApi {
            open_v2: load_sym(module, b"sqlite3_open_v2\0")?,
            close_v2: load_sym(module, b"sqlite3_close_v2\0")?,
            busy_timeout: load_sym(module, b"sqlite3_busy_timeout\0")?,
            prepare_v2: load_sym(module, b"sqlite3_prepare_v2\0")?,
            step: load_sym(module, b"sqlite3_step\0")?,
            finalize: load_sym(module, b"sqlite3_finalize\0")?,
            exec: load_sym(module, b"sqlite3_exec\0")?,
            free: load_sym(module, b"sqlite3_free\0")?,
            column_int64: load_sym(module, b"sqlite3_column_int64\0")?,
            column_text: load_sym(module, b"sqlite3_column_text\0")?,
            column_blob: load_sym(module, b"sqlite3_column_blob\0")?,
            column_bytes: load_sym(module, b"sqlite3_column_bytes\0")?,
            bind_int64: load_sym(module, b"sqlite3_bind_int64\0")?,
            bind_text: load_sym(module, b"sqlite3_bind_text\0")?,
            bind_blob: load_sym(module, b"sqlite3_bind_blob\0")?,
            errmsg: load_sym(module, b"sqlite3_errmsg\0")?,
        })
    })
    .as_ref()
}

pub struct SqliteDb {
    handle: *mut c_void,
}

impl SqliteDb {
    pub fn try_open_readonly(path: &Path, busy_timeout_ms: i32) -> Option<Self> {
        let api = api()?;
        let wal_path = format!("{}-wal", path.to_string_lossy());
        let has_wal = Path::new(&wal_path).exists();

        let mut db: *mut c_void = std::ptr::null_mut();
        let mut rc;

        if !has_wal {
            let abs = std::fs::canonicalize(path)
                .map(|p| {
                    let s = p.to_string_lossy().into_owned();
                    s.strip_prefix(r"\\?\").unwrap_or(&s).to_string()
                })
                .unwrap_or_else(|_| path.to_string_lossy().into_owned());
            let normalized = abs
                .replace('\\', "/")
                .replace('%', "%25")
                .replace('#', "%23")
                .replace('?', "%3f");
            let uri = format!("file:///{normalized}?mode=ro&immutable=1");
            if let Ok(c_uri) = CString::new(uri) {
                rc = unsafe {
                    (api.open_v2)(
                        c_uri.as_ptr(),
                        &mut db,
                        SQLITE_OPEN_READONLY | SQLITE_OPEN_NOMUTEX | SQLITE_OPEN_URI,
                        std::ptr::null(),
                    )
                };
            } else {
                rc = 1;
            }
            if rc != SQLITE_OK || db.is_null() {
                if !db.is_null() {
                    unsafe {
                        (api.close_v2)(db);
                    }
                    db = std::ptr::null_mut();
                }
                let c_path = CString::new(path.to_string_lossy().as_bytes()).ok()?;
                rc = unsafe {
                    (api.open_v2)(
                        c_path.as_ptr(),
                        &mut db,
                        SQLITE_OPEN_READONLY | SQLITE_OPEN_NOMUTEX,
                        std::ptr::null(),
                    )
                };
            }
        } else {
            let c_path = CString::new(path.to_string_lossy().as_bytes()).ok()?;
            rc = unsafe {
                (api.open_v2)(
                    c_path.as_ptr(),
                    &mut db,
                    SQLITE_OPEN_READONLY | SQLITE_OPEN_NOMUTEX,
                    std::ptr::null(),
                )
            };
        }

        if rc != SQLITE_OK || db.is_null() {
            if !db.is_null() {
                unsafe {
                    (api.close_v2)(db);
                }
            }
            return None;
        }

        unsafe {
            (api.busy_timeout)(db, busy_timeout_ms);
        }
        Some(Self { handle: db })
    }

    #[allow(dead_code)]
    pub fn open_readwrite_create(path: &Path) -> Result<Self, String> {
        let api = api().ok_or_else(|| "winsqlite3.dll unavailable".to_string())?;
        let c_path = CString::new(path.to_string_lossy().as_bytes())
            .map_err(|_| "invalid path".to_string())?;
        let mut db: *mut c_void = std::ptr::null_mut();
        let rc = unsafe {
            (api.open_v2)(
                c_path.as_ptr(),
                &mut db,
                SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE | SQLITE_OPEN_NOMUTEX,
                std::ptr::null(),
            )
        };
        if rc != SQLITE_OK || db.is_null() {
            let msg = if !db.is_null() {
                let err = unsafe { Self::errmsg_raw(api, db) };
                unsafe {
                    (api.close_v2)(db);
                }
                err
            } else {
                format!("rc={rc}")
            };
            return Err(msg);
        }
        unsafe {
            (api.busy_timeout)(db, 1500);
        }
        Ok(Self { handle: db })
    }

    pub fn try_prepare(&self, sql: &str) -> Option<SqliteStmt<'_>> {
        let api = api()?;
        if self.handle.is_null() {
            return None;
        }
        let c_sql = CString::new(sql).ok()?;
        let mut stmt: *mut c_void = std::ptr::null_mut();
        let rc = unsafe {
            (api.prepare_v2)(
                self.handle,
                c_sql.as_ptr(),
                sql.len() as c_int,
                &mut stmt,
                std::ptr::null_mut(),
            )
        };
        if rc != SQLITE_OK || stmt.is_null() {
            if !stmt.is_null() {
                unsafe {
                    (api.finalize)(stmt);
                }
            }
            return None;
        }
        Some(SqliteStmt {
            stmt,
            _db: std::marker::PhantomData,
        })
    }

    #[allow(dead_code)]
    pub fn execute(&self, sql: &str) -> Result<(), String> {
        let api = api().ok_or_else(|| "winsqlite3.dll unavailable".to_string())?;
        let c_sql = CString::new(sql).map_err(|_| "invalid sql".to_string())?;
        let mut err_ptr: *mut c_char = std::ptr::null_mut();
        let rc = unsafe {
            (api.exec)(
                self.handle,
                c_sql.as_ptr(),
                std::ptr::null(),
                std::ptr::null_mut(),
                &mut err_ptr,
            )
        };
        if rc != SQLITE_OK {
            let msg = if !err_ptr.is_null() {
                let s = unsafe { std::ffi::CStr::from_ptr(err_ptr) }
                    .to_string_lossy()
                    .into_owned();
                unsafe {
                    (api.free)(err_ptr as *mut c_void);
                }
                s
            } else {
                unsafe { Self::errmsg_raw(api, self.handle) }
            };
            return Err(msg);
        }
        Ok(())
    }

    #[allow(dead_code)]
    unsafe fn errmsg_raw(api: &WinSqliteApi, db: *mut c_void) -> String {
        let p = (api.errmsg)(db);
        if p.is_null() {
            "unknown".to_string()
        } else {
            std::ffi::CStr::from_ptr(p).to_string_lossy().into_owned()
        }
    }
}

impl Drop for SqliteDb {
    fn drop(&mut self) {
        if !self.handle.is_null() {
            if let Some(api) = api() {
                unsafe {
                    (api.close_v2)(self.handle);
                }
            }
            self.handle = std::ptr::null_mut();
        }
    }
}

pub struct SqliteStmt<'db> {
    stmt: *mut c_void,
    _db: std::marker::PhantomData<&'db SqliteDb>,
}

impl<'db> SqliteStmt<'db> {
    pub fn step(&mut self) -> bool {
        if self.stmt.is_null() {
            return false;
        }
        api()
            .map(|a| unsafe { (a.step)(self.stmt) == SQLITE_ROW })
            .unwrap_or(false)
    }

    #[allow(dead_code)]
    pub fn step_done(&mut self) -> Result<(), String> {
        let api = api().ok_or_else(|| "winsqlite3.dll unavailable".to_string())?;
        let rc = unsafe { (api.step)(self.stmt) };
        if rc != SQLITE_DONE && rc != SQLITE_ROW {
            return Err(format!("SQLite step failed: rc={rc}"));
        }
        Ok(())
    }

    pub fn get_i64(&self, col: c_int) -> i64 {
        api()
            .map(|a| unsafe { (a.column_int64)(self.stmt, col) })
            .unwrap_or(0)
    }

    pub fn get_string(&self, col: c_int) -> String {
        let Some(api) = api() else {
            return String::new();
        };
        unsafe {
            let ptr = (api.column_text)(self.stmt, col);
            if ptr.is_null() {
                return String::new();
            }
            let len = (api.column_bytes)(self.stmt, col);
            if len <= 0 {
                return String::new();
            }
            let slice = std::slice::from_raw_parts(ptr, len as usize);
            String::from_utf8_lossy(slice).into_owned()
        }
    }

    pub fn get_blob(&self, col: c_int) -> &[u8] {
        let Some(api) = api() else {
            return &[];
        };
        unsafe {
            let ptr = (api.column_blob)(self.stmt, col);
            if ptr.is_null() {
                return &[];
            }
            let len = (api.column_bytes)(self.stmt, col);
            if len <= 0 {
                return &[];
            }
            std::slice::from_raw_parts(ptr, len as usize)
        }
    }

    #[allow(dead_code)]
    pub fn bind_i64(&mut self, index_1_based: c_int, value: i64) {
        if let Some(api) = api() {
            unsafe {
                (api.bind_int64)(self.stmt, index_1_based, value);
            }
        }
    }

    #[allow(dead_code)]
    pub fn bind_text(&mut self, index_1_based: c_int, value: &str) {
        if let Some(api) = api() {
            unsafe {
                (api.bind_text)(
                    self.stmt,
                    index_1_based,
                    value.as_ptr() as *const c_char,
                    value.len() as c_int,
                    SQLITE_TRANSIENT,
                );
            }
        }
    }

    #[allow(dead_code)]
    pub fn bind_blob(&mut self, index_1_based: c_int, value: &[u8]) {
        if let Some(api) = api() {
            unsafe {
                (api.bind_blob)(
                    self.stmt,
                    index_1_based,
                    value.as_ptr() as *const c_void,
                    value.len() as c_int,
                    SQLITE_TRANSIENT,
                );
            }
        }
    }
}

impl Drop for SqliteStmt<'_> {
    fn drop(&mut self) {
        if !self.stmt.is_null() {
            if let Some(api) = api() {
                unsafe {
                    (api.finalize)(self.stmt);
                }
            }
            self.stmt = std::ptr::null_mut();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn opens_writes_and_reads_via_winsqlite3() {
        let dir = std::env::temp_dir().join(format!(
            "cockpit_sqlite_test_{}",
            crate::reset_time::now_utc_ms()
        ));
        std::fs::create_dir_all(&dir).unwrap();
        let db_path = dir.join("test.db");

        {
            let db = SqliteDb::open_readwrite_create(&db_path).unwrap();
            db.execute("CREATE TABLE t (id INTEGER PRIMARY KEY, name TEXT, payload BLOB);")
                .unwrap();
            let mut ins = db
                .try_prepare("INSERT INTO t (id, name, payload) VALUES (?1, ?2, ?3);")
                .unwrap();
            ins.bind_i64(1, 7);
            ins.bind_text(2, "hello");
            ins.bind_blob(3, &[1, 2, 3, 4]);
            ins.step_done().unwrap();
        }

        let ro = SqliteDb::try_open_readonly(&db_path, 1500).unwrap();
        let mut q = ro.try_prepare("SELECT id, name, payload FROM t LIMIT 1;").unwrap();
        assert!(q.step());
        assert_eq!(q.get_i64(0), 7);
        assert_eq!(q.get_string(1), "hello");
        assert_eq!(q.get_blob(2), &[1, 2, 3, 4]);
        drop(q);
        drop(ro);

        let _ = std::fs::remove_dir_all(&dir);
    }
}
