use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::time::UNIX_EPOCH;

use crate::discovery::user_profile_dir;
use crate::ipc::{ActiveSessionContext, SessionSurfaceKind};
use crate::protobuf::{ProtobufReader, WIRE_LENGTH_DELIMITED, WIRE_VARINT};
use crate::reset_time::format_rfc3339_utc;
use crate::sqlite::SqliteDb;

const MAX_CANDIDATES_TO_INSPECT: usize = 15;

pub const GEMINI_CONTEXT_WINDOW_TOKENS: i64 = 1_000_000;
pub const CLAUDE_CONTEXT_WINDOW_TOKENS: i64 = 200_000;
pub const OPENAI_CONTEXT_WINDOW_TOKENS: i64 = 400_000;
pub const OPENAI_LONG_CONTEXT_WINDOW_TOKENS: i64 = 1_050_000;

#[derive(Debug, Default)]
struct RawUsage {
    model_enum: i64,
    input_tokens: i64,
    combined_output_tokens: i64,
    cache_write_tokens: i64,
    cache_read_tokens: i64,
    provider_id: i64,
    pure_output_tokens: i64,
    thinking_tokens: i64,
}

#[derive(Debug, Clone)]
pub struct ParsedGenCall {
    pub model_display_name: String,
    pub provider_name: String,
    pub input_tokens: i64,
    pub cache_read_tokens: i64,
    pub cache_write_tokens: i64,
    pub trajectory_source: String,
    pub root_cascade_id: String,
}

#[derive(Debug, Clone)]
struct DbCandidate {
    conversation_id: String,
    db_path: PathBuf,
    is_cli: bool,
    is_t3: bool,
    effective_mtime_ns: u128,
}

struct SummarySnippet {
    title: String,
    preview: String,
    agent_name: String,
    is_cli: bool,
    is_subagent_or_swarm: bool,
}

struct LatestGenResult {
    context_tokens: i64,
    model_display_name: String,
    provider_name: String,
    trajectory_source: String,
    db_source_code: i32,
}

pub fn resolve_data_directories(
    custom_ide_dir: Option<&str>,
    custom_cli_dir: Option<&str>,
) -> (PathBuf, PathBuf) {
    let home = user_profile_dir().unwrap_or_else(|| PathBuf::from("."));
    let default_gemini = home.join(".gemini");

    let ide_dir = custom_ide_dir
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(PathBuf::from)
        .unwrap_or_else(|| default_gemini.join("antigravity"));

    let cli_dir = if let Some(cli) = custom_cli_dir.map(str::trim).filter(|s| !s.is_empty()) {
        PathBuf::from(cli)
    } else {
        let sibling_cli = ide_dir
            .parent()
            .map(|p| p.join("antigravity-cli"))
            .unwrap_or_else(|| default_gemini.join("antigravity-cli"));
        if sibling_cli.exists() {
            sibling_cli
        } else {
            default_gemini.join("antigravity-cli")
        }
    };

    (ide_dir, cli_dir)
}

fn normalize_for_match(raw: &str) -> String {
    if raw.trim().is_empty() {
        return String::new();
    }

    let mut out = String::with_capacity(raw.len() + 2);
    out.push(' ');
    let mut prev_space = true;
    for ch in raw.chars() {
        let mapped = match ch {
            '-' | '_' | '.' | '(' | ')' | '/' | ':' => ' ',
            _ => ch.to_ascii_lowercase(),
        };

        if mapped.is_whitespace() {
            if !prev_space {
                out.push(' ');
                prev_space = true;
            }
        } else {
            out.push(mapped);
            prev_space = false;
        }
    }

    if !prev_space {
        out.push(' ');
    }

    if out.len() <= 1 {
        String::new()
    } else {
        out
    }
}

fn has_token(normalized: &str, padded_token: &str) -> bool {
    !normalized.is_empty() && normalized.contains(padded_token)
}

fn has_any_token(normalized_model: &str, normalized_provider: &str, padded_token: &str) -> bool {
    has_token(normalized_model, padded_token) || has_token(normalized_provider, padded_token)
}

pub fn get_context_window_tokens(model_display_name: &str, provider_name: &str) -> i64 {
    let model_norm = normalize_for_match(model_display_name);
    let provider_norm = normalize_for_match(provider_name);

    if has_any_token(&model_norm, &provider_norm, " claude ")
        || has_any_token(&model_norm, &provider_norm, " anthropic ")
    {
        return CLAUDE_CONTEXT_WINDOW_TOKENS;
    }

    if has_any_token(&model_norm, &provider_norm, " gpt ")
        || has_any_token(&model_norm, &provider_norm, " openai ")
        || has_any_token(&model_norm, &provider_norm, " codex ")
        || has_any_token(&model_norm, &provider_norm, " o1 ")
        || has_any_token(&model_norm, &provider_norm, " o3 ")
        || has_any_token(&model_norm, &provider_norm, " o4 ")
        || has_token(&model_norm, " astra ")
    {
        if has_token(&model_norm, " astra ")
            || has_token(&model_norm, " gpt 6 ")
            || has_token(&model_norm, " sol ")
            || has_token(&model_norm, " terra ")
            || has_token(&model_norm, " luna ")
            || (has_token(&model_norm, " 5 4 ")
                && !has_token(&model_norm, " mini ")
                && !has_token(&model_norm, " nano "))
        {
            return OPENAI_LONG_CONTEXT_WINDOW_TOKENS;
        }
        return OPENAI_CONTEXT_WINDOW_TOKENS;
    }

    GEMINI_CONTEXT_WINDOW_TOKENS
}

pub fn discover_t3_acp_directories(t3_providers_root: Option<&Path>) -> Vec<PathBuf> {
    let root = match t3_providers_root {
        Some(p) => p.to_path_buf(),
        None => user_profile_dir()
            .unwrap_or_else(|| PathBuf::from("."))
            .join(".t3")
            .join("userdata")
            .join("providers")
            .join("antigravity"),
    };

    if !root.is_dir() {
        return Vec::new();
    }

    let mut seen = HashSet::new();
    let mut results = Vec::new();
    let mut try_add = |dir: PathBuf| {
        if !dir.is_dir() {
            return;
        }
        let key = normalize_dir_key(&dir);
        if seen.insert(key) {
            results.push(dir);
        }
    };

    if root.join("conversations").is_dir() || root.join("conversation_summaries.db").is_file() {
        try_add(root);
    } else if let Ok(entries) = fs::read_dir(&root) {
        for entry in entries.flatten() {
            let path = entry.path();
            if path.is_dir() {
                try_add(path.join("antigravity-acp"));
            }
        }
    }

    results.sort_by_key(|p| p.to_string_lossy().to_ascii_lowercase());
    results
}

fn normalize_dir_key(path: &Path) -> String {
    path.to_string_lossy()
        .trim_end_matches(['\\', '/'])
        .to_ascii_lowercase()
}

fn resolve_distinct_t3_directories(
    ide_dir: &Path,
    cli_dir: &Path,
    custom_t3_dirs: Option<&[PathBuf]>,
) -> Vec<PathBuf> {
    let discovered;
    let candidates: &[PathBuf] = match custom_t3_dirs {
        Some(dirs) => dirs,
        None => {
            discovered = discover_t3_acp_directories(None);
            &discovered
        }
    };

    if candidates.is_empty() {
        return Vec::new();
    }

    let mut seen = HashSet::new();
    seen.insert(normalize_dir_key(ide_dir));
    seen.insert(normalize_dir_key(cli_dir));

    let mut results = Vec::new();
    for dir in candidates {
        if !dir.is_dir() {
            continue;
        }
        let key = normalize_dir_key(dir);
        if seen.insert(key) {
            results.push(dir.clone());
        }
    }

    results.sort_by_key(|p| p.to_string_lossy().to_ascii_lowercase());
    results
}

pub fn scan_latest_active_session(
    custom_ide_dir: Option<&str>,
    custom_cli_dir: Option<&str>,
) -> Option<ActiveSessionContext> {
    scan_latest_active_session_with_t3(custom_ide_dir, custom_cli_dir, None)
}

pub fn scan_latest_active_session_with_t3(
    custom_ide_dir: Option<&str>,
    custom_cli_dir: Option<&str>,
    custom_t3_dirs: Option<&[PathBuf]>,
) -> Option<ActiveSessionContext> {
    let (ide_dir, cli_dir) = resolve_data_directories(custom_ide_dir, custom_cli_dir);
    let t3_dirs = resolve_distinct_t3_directories(&ide_dir, &cli_dir, custom_t3_dirs);
    let mut candidates = Vec::new();

    collect_candidates(&ide_dir, false, false, &mut candidates);
    if !ide_dir
        .to_string_lossy()
        .eq_ignore_ascii_case(&cli_dir.to_string_lossy())
    {
        collect_candidates(&cli_dir, true, false, &mut candidates);
    }
    for t3_dir in &t3_dirs {
        collect_candidates(t3_dir, false, true, &mut candidates);
    }

    if candidates.is_empty() {
        return None;
    }

    let mut best_by_id: HashMap<String, DbCandidate> = HashMap::new();
    for c in candidates {
        let key = c.conversation_id.to_ascii_lowercase();
        match best_by_id.get(&key) {
            Some(existing) if existing.effective_mtime_ns >= c.effective_mtime_ns => {}
            _ => {
                best_by_id.insert(key, c);
            }
        }
    }

    let mut ordered: Vec<DbCandidate> = best_by_id.into_values().collect();
    ordered.sort_by(|a, b| b.effective_mtime_ns.cmp(&a.effective_mtime_ns));
    ordered.truncate(MAX_CANDIDATES_TO_INSPECT);

    let mut summary_sources: Vec<(PathBuf, bool)> =
        vec![(ide_dir.join("conversation_summaries.db"), false)];
    if !ide_dir
        .to_string_lossy()
        .eq_ignore_ascii_case(&cli_dir.to_string_lossy())
    {
        summary_sources.push((cli_dir.join("conversation_summaries.db"), true));
    }
    for t3_dir in &t3_dirs {
        summary_sources.push((t3_dir.join("conversation_summaries.db"), false));
    }

    for cand in ordered {
        let summary = read_single_summary(&summary_sources, &cand.conversation_id);
        if summary
            .as_ref()
            .map(|s| s.is_subagent_or_swarm)
            .unwrap_or(false)
        {
            continue;
        }

        let Some(parsed) = try_read_latest_context_from_db(&cand.db_path, &cand.conversation_id) else {
            continue;
        };

        let is_t3 = cand.is_t3;
        let is_cli = cand.is_cli
            || summary.as_ref().map(|s| s.is_cli).unwrap_or(false)
            || parsed.db_source_code == 17
            || parsed
                .trajectory_source
                .to_ascii_lowercase()
                .contains("cli");

        let surface = if is_t3 {
            SessionSurfaceKind::T3
        } else if is_cli {
            SessionSurfaceKind::Cli
        } else {
            SessionSurfaceKind::VsCode
        };

        let title = resolve_title(
            &cand.conversation_id,
            summary.as_ref().map(|s| s.title.as_str()),
            summary.as_ref().map(|s| s.preview.as_str()),
            summary.as_ref().map(|s| s.agent_name.as_str()),
        );

        let max_ctx = get_context_window_tokens(&parsed.model_display_name, &parsed.provider_name);
        let fill_pct = if max_ctx > 0 {
            ((parsed.context_tokens as f64) * 100.0 / (max_ctx as f64)).clamp(0.0, 100.0)
        } else {
            0.0
        };

        let updated_ms = (cand.effective_mtime_ns / 1_000_000) as i64;
        return Some(ActiveSessionContext {
            conversation_id: cand.conversation_id,
            title,
            model_display_name: parsed.model_display_name,
            provider_name: parsed.provider_name,
            surface,
            context_tokens: parsed.context_tokens,
            max_context_tokens: max_ctx,
            fill_percent: fill_pct,
            updated_at: format_rfc3339_utc(updated_ms),
        });
    }

    None
}

fn collect_candidates(root_dir: &Path, is_cli: bool, is_t3: bool, target: &mut Vec<DbCandidate>) {
    let conv_dir = root_dir.join("conversations");
    let Ok(entries) = fs::read_dir(&conv_dir) else {
        return;
    };

    for entry in entries.flatten() {
        let path = entry.path();
        if path.extension().and_then(|e| e.to_str()) != Some("db") {
            continue;
        }
        let Some(id) = path
            .file_stem()
            .and_then(|s| s.to_str())
            .filter(|s| !s.trim().is_empty())
        else {
            continue;
        };
        let mtime = safe_get_effective_mtime_ns(&path);
        if mtime == 0 {
            continue;
        }
        target.push(DbCandidate {
            conversation_id: id.to_string(),
            db_path: path,
            is_cli,
            is_t3,
            effective_mtime_ns: mtime,
        });
    }
}

fn safe_get_effective_mtime_ns(db_path: &Path) -> u128 {
    let mut best = file_mtime_ns(db_path);
    let wal_path = PathBuf::from(format!("{}-wal", db_path.to_string_lossy()));
    let wal = file_mtime_ns(&wal_path);
    if wal > best {
        best = wal;
    }
    best
}

fn file_mtime_ns(path: &Path) -> u128 {
    fs::metadata(path)
        .and_then(|m| m.modified())
        .ok()
        .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
        .map(|d| d.as_nanos())
        .unwrap_or(0)
}

fn read_single_summary(
    summary_sources: &[(PathBuf, bool)],
    conversation_id: &str,
) -> Option<SummarySnippet> {
    let mut merged: Option<SummarySnippet> = None;
    for (db_path, is_cli_db) in summary_sources {
        let Some(next) = query_summary_db(db_path, *is_cli_db, conversation_id) else {
            continue;
        };
        merged = Some(match merged {
            None => next,
            Some(prev) => SummarySnippet {
                title: if !prev.title.trim().is_empty() { prev.title } else { next.title },
                preview: if !prev.preview.trim().is_empty() { prev.preview } else { next.preview },
                agent_name: if !prev.agent_name.trim().is_empty() { prev.agent_name } else { next.agent_name },
                is_cli: prev.is_cli || next.is_cli,
                is_subagent_or_swarm: prev.is_subagent_or_swarm || next.is_subagent_or_swarm,
            },
        });
    }
    merged
}

fn query_summary_db(
    db_path: &Path,
    is_cli_db: bool,
    conversation_id: &str,
) -> Option<SummarySnippet> {
    if !db_path.exists() {
        return None;
    }
    let db = SqliteDb::try_open_readonly(db_path, 1500)?;
    let escaped_id = conversation_id.replace('\'', "''");
    let sql = format!(
        "SELECT title, preview, source, agent_name, parent_conversation_id, nesting_depth, group_id \
         FROM conversation_summaries WHERE conversation_id = '{escaped_id}' LIMIT 1"
    );
    let mut stmt = db.try_prepare(&sql)?;
    if !stmt.step() {
        return None;
    }

    let title = stmt.get_string(0).trim().to_string();
    let preview = stmt.get_string(1).trim().to_string();
    let source = stmt.get_string(2);
    let agent_name = stmt.get_string(3).trim().to_string();
    let parent_id = stmt.get_string(4).trim().to_string();
    let nesting = stmt.get_i64(5);
    let group_id = stmt.get_string(6).trim().to_string();

    let is_sub = !group_id.is_empty()
        || nesting > 0
        || !parent_id.is_empty()
        || !agent_name.is_empty();
    let is_cli = is_cli_db || source.to_ascii_lowercase().contains("cli");

    Some(SummarySnippet {
        title,
        preview,
        agent_name,
        is_cli,
        is_subagent_or_swarm: is_sub,
    })
}

fn try_read_latest_context_from_db(
    db_path: &Path,
    conversation_id: &str,
) -> Option<LatestGenResult> {
    let db = SqliteDb::try_open_readonly(db_path, 1500)?;
    let mut db_source_code = 0i32;
    if let Some(mut meta_stmt) = db.try_prepare("SELECT source FROM trajectory_meta LIMIT 1") {
        if meta_stmt.step() {
            db_source_code = meta_stmt.get_i64(0) as i32;
        }
    }

    let mut gen_stmt = db.try_prepare("SELECT data FROM gen_metadata ORDER BY idx DESC LIMIT 5")?;
    while gen_stmt.step() {
        let blob = gen_stmt.get_blob(0);
        if blob.is_empty() {
            continue;
        }
        let Some(gen) = try_parse_gen_metadata(blob) else {
            continue;
        };

        if !gen.root_cascade_id.trim().is_empty()
            && !gen.root_cascade_id.eq_ignore_ascii_case(conversation_id)
        {
            return None;
        }

        let ctx = gen.input_tokens + gen.cache_read_tokens + gen.cache_write_tokens;
        if ctx <= 0 {
            continue;
        }

        return Some(LatestGenResult {
            context_tokens: ctx,
            model_display_name: gen.model_display_name,
            provider_name: gen.provider_name,
            trajectory_source: gen.trajectory_source,
            db_source_code,
        });
    }

    None
}

pub fn try_parse_gen_metadata(data: &[u8]) -> Option<ParsedGenCall> {
    let mut has_gen_info = false;
    let mut model_enum = 0i64;
    let mut model_slug = String::new();
    let mut model_display = String::new();
    let mut model_enum_placeholder = String::new();
    let mut trajectory_source = String::new();
    let mut root_cascade_id = String::new();

    let mut primary_usage: Option<RawUsage> = None;
    let mut fallback_usage: Option<RawUsage> = None;

    let mut top = ProtobufReader::new(data);
    while let Some((field, wt)) = top.try_read_tag() {
        if field == 1 && wt == WIRE_LENGTH_DELIMITED {
            let Some(gen_msg) = top.try_read_length_delimited() else {
                break;
            };
            has_gen_info = true;
            let mut gr = ProtobufReader::new(gen_msg);
            while let Some((gf, gwt)) = gr.try_read_tag() {
                if gf == 3 && gwt == WIRE_VARINT {
                    if let Some(me) = gr.try_read_i64() {
                        model_enum = me;
                    }
                } else if gf == 4 && gwt == WIRE_LENGTH_DELIMITED {
                    if let Some(u_msg) = gr.try_read_length_delimited() {
                        primary_usage = Some(parse_usage_submessage(u_msg));
                    }
                } else if (gf == 11 || gf == 12) && gwt == WIRE_LENGTH_DELIMITED {
                    if let Some(dur_msg) = gr.try_read_length_delimited() {
                        let _ = ProtobufReader::try_read_duration_ms(dur_msg);
                    }
                } else if gf == 17 && gwt == WIRE_LENGTH_DELIMITED {
                    if let Some(wrap_msg) = gr.try_read_length_delimited() {
                        let mut wr = ProtobufReader::new(wrap_msg);
                        while let Some((wf, wwt)) = wr.try_read_tag() {
                            if wf == 2 && wwt == WIRE_LENGTH_DELIMITED {
                                if let Some(u2_msg) = wr.try_read_length_delimited() {
                                    fallback_usage = Some(parse_usage_submessage(u2_msg));
                                }
                            } else if !wr.try_skip(wwt) {
                                break;
                            }
                        }
                    }
                } else if gf == 19 && gwt == WIRE_LENGTH_DELIMITED {
                    if let Some(slug) = gr.try_read_string() {
                        model_slug = slug;
                    }
                } else if gf == 20 && gwt == WIRE_LENGTH_DELIMITED {
                    if let Some(kv_msg) = gr.try_read_length_delimited() {
                        let (k, v) = parse_key_value_pair(kv_msg);
                        match k.as_str() {
                            "trajectory_source" => trajectory_source = v,
                            "root_cascade_id" => root_cascade_id = v,
                            "model_enum" => model_enum_placeholder = v,
                            _ => {}
                        }
                    }
                } else if gf == 21 && gwt == WIRE_LENGTH_DELIMITED {
                    if let Some(disp) = gr.try_read_string() {
                        model_display = disp;
                    }
                } else if !gr.try_skip(gwt) {
                    break;
                }
            }
        } else if !top.try_skip(wt) {
            break;
        }
    }

    if !has_gen_info {
        return None;
    }

    let u = primary_usage.or(fallback_usage).unwrap_or_default();
    if model_enum == 0 && u.model_enum != 0 {
        model_enum = u.model_enum;
    }
    let _ = (u.combined_output_tokens, u.pure_output_tokens, u.thinking_tokens);

    let resolved_display = resolve_model_display_name(
        &model_display,
        model_enum,
        &model_slug,
        &model_enum_placeholder,
    );
    let provider = resolve_provider_name(u.provider_id, &model_slug, &resolved_display);

    Some(ParsedGenCall {
        model_display_name: resolved_display,
        provider_name: provider,
        input_tokens: u.input_tokens.max(0),
        cache_read_tokens: u.cache_read_tokens.max(0),
        cache_write_tokens: u.cache_write_tokens.max(0),
        trajectory_source,
        root_cascade_id,
    })
}

fn parse_usage_submessage(span: &[u8]) -> RawUsage {
    let mut u = RawUsage::default();
    let mut r = ProtobufReader::new(span);
    while let Some((f, wt)) = r.try_read_tag() {
        if wt == WIRE_VARINT {
            if let Some(val) = r.try_read_i64() {
                match f {
                    1 => u.model_enum = val,
                    2 => u.input_tokens = val,
                    3 => u.combined_output_tokens = val,
                    4 => u.cache_write_tokens = val,
                    5 => u.cache_read_tokens = val,
                    6 => u.provider_id = val,
                    9 => u.pure_output_tokens = val,
                    10 => u.thinking_tokens = val,
                    _ => {}
                }
            }
        } else if !r.try_skip(wt) {
            break;
        }
    }
    u
}

fn parse_key_value_pair(span: &[u8]) -> (String, String) {
    let mut key = String::new();
    let mut value = String::new();
    let mut r = ProtobufReader::new(span);
    while let Some((f, wt)) = r.try_read_tag() {
        if f == 1 && wt == WIRE_LENGTH_DELIMITED {
            if let Some(k) = r.try_read_string() {
                key = k;
            }
        } else if f == 2 && wt == WIRE_LENGTH_DELIMITED {
            if let Some(v) = r.try_read_string() {
                value = v;
            }
        } else if !r.try_skip(wt) {
            break;
        }
    }
    (key, value)
}

pub fn resolve_model_display_name(
    raw_display_name: &str,
    model_enum: i64,
    model_slug: &str,
    placeholder_enum: &str,
) -> String {
    let trimmed_disp = raw_display_name.trim();
    if !trimmed_disp.is_empty() {
        return trimmed_disp.to_string();
    }

    match model_enum {
        1525 => return "Gemini 4 Hydrogen (High)".to_string(),
        1526 => return "Gemini 4 Hydrogen (Medium)".to_string(),
        1532 => return "Gemini 4 Neon (High)".to_string(),
        1533 => return "Gemini 4 Neon (Medium)".to_string(),
        1437 => return "Gemini 4 Carbon (Medium)".to_string(),
        1418 => return "Gemini 4 Argon (Medium)".to_string(),
        1320 => return "Gemini 3.8 Flash (Low)".to_string(),
        _ => {}
    }

    let trimmed_slug = model_slug.trim();
    if !trimmed_slug.is_empty() {
        return humanize_slug(trimmed_slug);
    }

    let trimmed_ph = placeholder_enum.trim();
    if !trimmed_ph.is_empty() {
        const PREFIX: &str = "MODEL_PLACEHOLDER_";
        if trimmed_ph.len() >= PREFIX.len()
            && trimmed_ph[..PREFIX.len()].eq_ignore_ascii_case(PREFIX)
        {
            return format!("Model {}", &trimmed_ph[PREFIX.len()..]);
        }
        return trimmed_ph.to_string();
    }

    if model_enum > 0 {
        format!("Model M{model_enum}")
    } else {
        "Unknown".to_string()
    }
}

pub fn resolve_provider_name(provider_id: i64, slug: &str, display_name: &str) -> String {
    let combined = format!("{slug} {display_name}");
    let probe = combined.to_ascii_lowercase();
    if probe.contains("claude") || probe.contains("anthropic") {
        return "Anthropic Claude".to_string();
    }
    let norm = normalize_for_match(&combined);
    if probe.contains("gpt")
        || probe.contains("openai")
        || has_token(&norm, " astra ")
        || probe.contains("o1")
        || probe.contains("o3")
        || has_token(&norm, " o4 ")
    {
        return "OpenAI".to_string();
    }
    if provider_id == 24 || probe.contains("gemini") {
        return "Google Gemini".to_string();
    }
    "Other".to_string()
}

fn humanize_slug(slug: &str) -> String {
    slug.split(['-', '_'])
        .filter(|p| !p.is_empty())
        .map(|p| {
            if p.eq_ignore_ascii_case("gpt") {
                "GPT".to_string()
            } else {
                let mut chars = p.chars();
                match chars.next() {
                    Some(first) => {
                        let mut s = first.to_uppercase().to_string();
                        s.push_str(chars.as_str());
                        s
                    }
                    None => String::new(),
                }
            }
        })
        .collect::<Vec<_>>()
        .join(" ")
}

pub fn resolve_title(
    conversation_id: &str,
    title: Option<&str>,
    preview: Option<&str>,
    agent_name: Option<&str>,
) -> String {
    if let Some(t) = title.map(str::trim).filter(|s| !s.is_empty()) {
        return t.to_string();
    }

    if let Some(p) = preview.map(str::trim).filter(|s| !s.is_empty()) {
        let lower = p.to_ascii_lowercase();
        if !lower.starts_with("you did not call any tools")
            && !lower.starts_with("this is a system-generated message")
        {
            if let Some(first_line) = p
                .lines()
                .map(str::trim)
                .find(|l| !l.is_empty())
            {
                let mut line = first_line;
                const CTX_PREFIX: &str = "Контекст:";
                if let Some(rest) = line.strip_prefix(CTX_PREFIX) {
                    line = rest.trim();
                }
                let char_count = line.chars().count();
                if char_count > 68 {
                    let truncated: String = line.chars().take(65).collect();
                    return format!("{}…", truncated.trim_end());
                }
                return line.to_string();
            }
        }
    }

    let short_id = short_conversation_id(conversation_id);
    if let Some(agent) = agent_name.map(str::trim).filter(|s| !s.is_empty()) {
        return format!("{agent} #{short_id}");
    }
    format!("#{short_id}")
}

pub fn short_conversation_id(conversation_id: &str) -> String {
    let trimmed = conversation_id.trim();
    if trimmed.is_empty() {
        return "unknown".to_string();
    }
    if let Some(idx) = trimmed.find('-') {
        if idx >= 6 {
            return trimmed[..idx].to_string();
        }
    }
    trimmed.chars().take(8).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn push_varint(out: &mut Vec<u8>, mut v: u64) {
        loop {
            let b = (v & 0x7F) as u8;
            v >>= 7;
            if v == 0 {
                out.push(b);
                break;
            }
            out.push(b | 0x80);
        }
    }

    fn push_tag(out: &mut Vec<u8>, field: u32, wt: u32) {
        push_varint(out, ((field as u64) << 3) | (wt as u64));
    }

    fn push_bytes(out: &mut Vec<u8>, field: u32, bytes: &[u8]) {
        push_tag(out, field, WIRE_LENGTH_DELIMITED);
        push_varint(out, bytes.len() as u64);
        out.extend_from_slice(bytes);
    }

    fn build_gen_blob(
        model_enum: i64,
        input: i64,
        cache_read: i64,
        cache_write: i64,
        provider_id: i64,
        display: &str,
        root_cascade_id: &str,
        source: &str,
    ) -> Vec<u8> {
        let mut usage = Vec::new();
        push_tag(&mut usage, 2, WIRE_VARINT);
        push_varint(&mut usage, input as u64);
        push_tag(&mut usage, 4, WIRE_VARINT);
        push_varint(&mut usage, cache_write as u64);
        push_tag(&mut usage, 5, WIRE_VARINT);
        push_varint(&mut usage, cache_read as u64);
        push_tag(&mut usage, 6, WIRE_VARINT);
        push_varint(&mut usage, provider_id as u64);

        let mut gen = Vec::new();
        push_tag(&mut gen, 3, WIRE_VARINT);
        push_varint(&mut gen, model_enum as u64);
        push_bytes(&mut gen, 4, &usage);
        if !display.is_empty() {
            push_bytes(&mut gen, 21, display.as_bytes());
        }
        if !root_cascade_id.is_empty() {
            let mut kv = Vec::new();
            push_bytes(&mut kv, 1, b"root_cascade_id");
            push_bytes(&mut kv, 2, root_cascade_id.as_bytes());
            push_bytes(&mut gen, 20, &kv);
        }
        if !source.is_empty() {
            let mut kv = Vec::new();
            push_bytes(&mut kv, 1, b"trajectory_source");
            push_bytes(&mut kv, 2, source.as_bytes());
            push_bytes(&mut gen, 20, &kv);
        }

        let mut top = Vec::new();
        push_bytes(&mut top, 1, &gen);
        top
    }

    #[test]
    fn scans_latest_non_subagent_session_and_computes_context_fill() {
        let root = std::env::temp_dir().join(format!(
            "cockpit_ctx_test_{}",
            crate::reset_time::now_utc_ms()
        ));
        let ide_dir = root.join("antigravity");
        let cli_dir = root.join("antigravity-cli");
        fs::create_dir_all(ide_dir.join("conversations")).unwrap();
        fs::create_dir_all(cli_dir.join("conversations")).unwrap();

        // Summaries DB in IDE dir marks sub-1 as subagent, main-1 as normal
        let sum_db = SqliteDb::open_readwrite_create(&ide_dir.join("conversation_summaries.db")).unwrap();
        sum_db
            .execute(
                "CREATE TABLE conversation_summaries (conversation_id TEXT PRIMARY KEY, title TEXT, preview TEXT, source TEXT, agent_name TEXT, parent_conversation_id TEXT, nesting_depth INTEGER, group_id TEXT);",
            )
            .unwrap();
        sum_db
            .execute(
                "INSERT INTO conversation_summaries VALUES ('main-1', 'Main Session', '', 'IDE', '', '', 0, '');",
            )
            .unwrap();
        sum_db
            .execute(
                "INSERT INTO conversation_summaries VALUES ('sub-1', 'Worker', '', 'IDE', 'research', 'main-1', 1, '');",
            )
            .unwrap();
        drop(sum_db);

        // main-1 DB (Gemini 4 Neon, 100k + 50k = 150k / 1M = 15%)
        let main_db = SqliteDb::open_readwrite_create(&ide_dir.join("conversations").join("main-1.db")).unwrap();
        main_db.execute("CREATE TABLE trajectory_meta (source INTEGER);").unwrap();
        main_db.execute("INSERT INTO trajectory_meta VALUES (1);").unwrap();
        main_db.execute("CREATE TABLE gen_metadata (idx INTEGER, data BLOB);").unwrap();
        let mut ins = main_db.try_prepare("INSERT INTO gen_metadata (idx, data) VALUES (?1, ?2);").unwrap();
        ins.bind_i64(1, 0);
        ins.bind_blob(2, &build_gen_blob(1533, 100_000, 50_000, 0, 24, "", "main-1", "IDE"));
        ins.step_done().unwrap();
        drop(ins);
        drop(main_db);

        std::thread::sleep(std::time::Duration::from_millis(20));

        // Newer sub-1 DB must be skipped in favor of main-1
        let sub_db = SqliteDb::open_readwrite_create(&ide_dir.join("conversations").join("sub-1.db")).unwrap();
        sub_db.execute("CREATE TABLE trajectory_meta (source INTEGER);").unwrap();
        sub_db.execute("CREATE TABLE gen_metadata (idx INTEGER, data BLOB);").unwrap();
        let mut ins_sub = sub_db.try_prepare("INSERT INTO gen_metadata (idx, data) VALUES (?1, ?2);").unwrap();
        ins_sub.bind_i64(1, 0);
        ins_sub.bind_blob(2, &build_gen_blob(1533, 300_000, 0, 0, 24, "", "main-1", "IDE"));
        ins_sub.step_done().unwrap();
        drop(ins_sub);
        drop(sub_db);

        let ctx = scan_latest_active_session_with_t3(ide_dir.to_str(), cli_dir.to_str(), Some(&[])).unwrap();
        assert_eq!(ctx.conversation_id, "main-1");
        assert_eq!(ctx.title, "Main Session");
        assert_eq!(ctx.model_display_name, "Gemini 4 Neon (Medium)");
        assert_eq!(ctx.provider_name, "Google Gemini");
        assert_eq!(ctx.surface, SessionSurfaceKind::VsCode);
        assert_eq!(ctx.context_tokens, 150_000);
        assert_eq!(ctx.max_context_tokens, GEMINI_CONTEXT_WINDOW_TOKENS);
        assert!((ctx.fill_percent - 15.0).abs() < 0.01);

        assert_eq!(get_context_window_tokens("Claude Sonnet 4.5", "Anthropic"), CLAUDE_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("Gemini 4 Neon (Medium)", "Google Gemini"), GEMINI_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("GPT-6.3 Astra", "OpenAI"), OPENAI_LONG_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("Astra 6.3", ""), OPENAI_LONG_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("GPT-6.2 Sol", "OpenAI"), OPENAI_LONG_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("gpt-6.1-terra", "OpenAI"), OPENAI_LONG_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("gpt-6-luna", "OpenAI"), OPENAI_LONG_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("GPT-5.4", "OpenAI"), OPENAI_LONG_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("GPT-5.4 Pro", "OpenAI"), OPENAI_LONG_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("GPT-5.4 Mini", "OpenAI"), OPENAI_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("GPT-5.4 Nano", "OpenAI"), OPENAI_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("GPT-5.3 Codex", "OpenAI"), OPENAI_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("GPT-5", "OpenAI"), OPENAI_CONTEXT_WINDOW_TOKENS);
        assert_eq!(get_context_window_tokens("o4-mini", "OpenAI"), OPENAI_CONTEXT_WINDOW_TOKENS);
        assert_eq!(resolve_provider_name(0, "astra-6.3", "Astra 6.3"), "OpenAI");

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn discovers_and_scans_t3_acp_session() {
        let root = std::env::temp_dir().join(format!(
            "cockpit_t3_ctx_test_{}",
            crate::reset_time::now_utc_ms()
        ));
        let ide_dir = root.join("antigravity");
        let cli_dir = root.join("antigravity-cli");
        let t3_providers_root = root.join("t3_providers_antigravity");
        let t3_acp_dir = t3_providers_root.join("deadbeef1234").join("antigravity-acp");
        fs::create_dir_all(ide_dir.join("conversations")).unwrap();
        fs::create_dir_all(cli_dir.join("conversations")).unwrap();
        fs::create_dir_all(t3_acp_dir.join("conversations")).unwrap();

        let discovered = discover_t3_acp_directories(Some(&t3_providers_root));
        assert_eq!(discovered, vec![t3_acp_dir.clone()]);

        let sum_db = SqliteDb::open_readwrite_create(&t3_acp_dir.join("conversation_summaries.db")).unwrap();
        sum_db
            .execute(
                "CREATE TABLE conversation_summaries (conversation_id TEXT PRIMARY KEY, title TEXT, preview TEXT, source TEXT, agent_name TEXT, parent_conversation_id TEXT, nesting_depth INTEGER, group_id TEXT);",
            )
            .unwrap();
        sum_db
            .execute(
                "INSERT INTO conversation_summaries VALUES ('t3-1', 'T3 ACP Task', '', 'CLI', '', '', 0, '');",
            )
            .unwrap();
        drop(sum_db);

        let t3_db = SqliteDb::open_readwrite_create(&t3_acp_dir.join("conversations").join("t3-1.db")).unwrap();
        t3_db.execute("CREATE TABLE trajectory_meta (source INTEGER);").unwrap();
        t3_db.execute("INSERT INTO trajectory_meta VALUES (17);").unwrap();
        t3_db.execute("CREATE TABLE gen_metadata (idx INTEGER, data BLOB);").unwrap();
        let mut ins = t3_db.try_prepare("INSERT INTO gen_metadata (idx, data) VALUES (?1, ?2);").unwrap();
        ins.bind_i64(1, 0);
        ins.bind_blob(2, &build_gen_blob(1533, 80_000, 20_000, 0, 24, "", "t3-1", "CLI"));
        ins.step_done().unwrap();
        drop(ins);
        drop(t3_db);

        let ctx = scan_latest_active_session_with_t3(
            ide_dir.to_str(),
            cli_dir.to_str(),
            Some(&discovered),
        )
        .unwrap();
        assert_eq!(ctx.conversation_id, "t3-1");
        assert_eq!(ctx.title, "T3 ACP Task");
        assert_eq!(ctx.surface, SessionSurfaceKind::T3);
        assert_eq!(ctx.context_tokens, 100_000);

        let _ = fs::remove_dir_all(&root);
    }
}
