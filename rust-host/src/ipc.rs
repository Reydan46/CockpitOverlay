use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum ConnectionState {
    Disconnected,
    Connecting,
    Connected,
    IncompatibleVersion,
    Unauthorized,
    Error,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum SessionSurfaceKind {
    VsCode,
    Cli,
    Subagent,
    Swarm,
    T3,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct QuotaWindow {
    pub id: String,
    pub label: String,
    pub percentage: i32,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub reset_at: Option<String>,
    pub is_exhausted: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AccountQuotaState {
    pub id: String,
    pub email: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub name: Option<String>,
    pub is_current: bool,
    pub disabled: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub subscription_tier: Option<String>,
    pub quota_status: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub updated_at: Option<String>,
    pub is_stale: bool,
    pub is_forbidden: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub five_hour: Option<QuotaWindow>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub weekly: Option<QuotaWindow>,
    #[serde(default)]
    pub extra_windows: Vec<QuotaWindow>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct OverlaySnapshot {
    pub state: ConnectionState,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub server_version: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub status_message: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub last_synced_at: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub active_account: Option<AccountQuotaState>,
    #[serde(default)]
    pub other_accounts: Vec<AccountQuotaState>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ActiveSessionContext {
    pub conversation_id: String,
    pub title: String,
    pub model_display_name: String,
    pub provider_name: String,
    pub surface: SessionSurfaceKind,
    pub context_tokens: i64,
    pub max_context_tokens: i64,
    pub fill_percent: f64,
    pub updated_at: String,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AnchorRect {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
    pub scale: f64,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum ProviderKind {
    Antigravity,
    Codex,
    Claude,
}

impl ProviderKind {
    pub fn display_name(self) -> &'static str {
        match self {
            ProviderKind::Antigravity => "Antigravity",
            ProviderKind::Codex => "Codex",
            ProviderKind::Claude => "Claude",
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum ExternalProviderStatus {
    Disabled,
    NotInstalled,
    Loading,
    Ready,
    SignedOut,
    Unsupported,
    Error,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ExternalProviderSnapshot {
    pub provider: ProviderKind,
    pub display_name: String,
    pub status: ExternalProviderStatus,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub status_message: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub email: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub subscription_tier: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub five_hour: Option<QuotaWindow>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub weekly: Option<QuotaWindow>,
    #[serde(default)]
    pub extra_windows: Vec<QuotaWindow>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub reset_credits_available: Option<i64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub last_synced_at: Option<String>,
    pub is_stale: bool,
    pub is_refreshing: bool,
}

impl ExternalProviderSnapshot {
    pub fn empty(
        provider: ProviderKind,
        status: ExternalProviderStatus,
        status_message: Option<String>,
    ) -> Self {
        Self {
            provider,
            display_name: provider.display_name().to_string(),
            status,
            status_message,
            email: None,
            subscription_tier: None,
            five_hour: None,
            weekly: None,
            extra_windows: Vec::new(),
            reset_credits_available: None,
            last_synced_at: None,
            is_stale: false,
            is_refreshing: false,
        }
    }

    pub fn is_visible(&self) -> bool {
        !matches!(
            self.status,
            ExternalProviderStatus::Disabled | ExternalProviderStatus::NotInstalled
        )
    }

    pub fn has_quotas(&self) -> bool {
        self.five_hour.is_some() || self.weekly.is_some() || !self.extra_windows.is_empty()
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "snake_case")]
pub enum HostToUiMessage {
    #[serde(rename_all = "camelCase")]
    State {
        snapshot: OverlaySnapshot,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        is_refreshing: Option<bool>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        switching_account_id: Option<String>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        last_error_message: Option<String>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        color_levels: Option<bool>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        show_context_bar: Option<bool>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        session_context: Option<ActiveSessionContext>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        autostart_enabled: Option<bool>,
    },
    #[serde(rename_all = "camelCase")]
    ShowPopup {
        #[serde(default, skip_serializing_if = "Option::is_none")]
        anchor: Option<AnchorRect>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        snapshot: Option<OverlaySnapshot>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        is_refreshing: Option<bool>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        switching_account_id: Option<String>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        last_error_message: Option<String>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        color_levels: Option<bool>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        show_context_bar: Option<bool>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        session_context: Option<ActiveSessionContext>,
    },
    HidePopup,
    ShowDashboard,
    #[serde(rename_all = "camelCase")]
    ShowAppearance {
        #[serde(default, skip_serializing_if = "Option::is_none")]
        anchor: Option<AnchorRect>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        autostart_enabled: Option<bool>,
    },
    Shutdown,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "snake_case")]
pub enum UiToHostMessage {
    #[serde(rename_all = "camelCase")]
    Hello {
        #[serde(default, skip_serializing_if = "Option::is_none")]
        mode: Option<String>,
    },
    Refresh,
    #[serde(rename_all = "camelCase")]
    SwitchAccount { account_id: String },
    OpenDashboard,
    ConfigChanged,
    CenterWidget,
    #[serde(rename_all = "camelCase")]
    SetAutostart { enabled: bool },
    #[serde(rename_all = "camelCase")]
    PopupHover { inside: bool },
    #[serde(rename_all = "camelCase")]
    PopupVisibility { visible: bool },
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn host_state_matches_csharp_wire_format() {
        let msg = HostToUiMessage::State {
            snapshot: OverlaySnapshot {
                state: ConnectionState::Connected,
                server_version: Some("0.5.3".into()),
                status_message: None,
                last_synced_at: Some("2026-12-08T12:00:00Z".into()),
                active_account: Some(AccountQuotaState {
                    id: "acc-1".into(),
                    email: "user@example.com".into(),
                    name: Some("Main".into()),
                    is_current: true,
                    disabled: false,
                    subscription_tier: Some("PRO".into()),
                    quota_status: "ok".into(),
                    updated_at: Some("2026-12-08T12:00:00Z".into()),
                    is_stale: false,
                    is_forbidden: false,
                    five_hour: Some(QuotaWindow {
                        id: "gemini-5h".into(),
                        label: "5h".into(),
                        percentage: 85,
                        reset_at: Some("2026-12-08T15:00:00Z".into()),
                        is_exhausted: false,
                    }),
                    weekly: None,
                    extra_windows: vec![],
                }),
                other_accounts: vec![],
            },
            is_refreshing: Some(false),
            switching_account_id: None,
            last_error_message: None,
            color_levels: Some(true),
            show_context_bar: Some(true),
            session_context: Some(ActiveSessionContext {
                conversation_id: "conv-1".into(),
                title: "Session".into(),
                model_display_name: "Gemini".into(),
                provider_name: "Google".into(),
                surface: SessionSurfaceKind::VsCode,
                context_tokens: 12000,
                max_context_tokens: 1000000,
                fill_percent: 1.2,
                updated_at: "2026-12-08T12:00:00Z".into(),
            }),
            autostart_enabled: Some(true),
        };

        let json = serde_json::to_string(&msg).unwrap();
        assert!(json.contains(r#""type":"state""#));
        assert!(json.contains(r#""state":"Connected""#));
        assert!(json.contains(r#""surface":"VsCode""#));
        assert!(json.contains(r#""isRefreshing":false"#));
        assert!(json.contains(r#""showContextBar":true"#));
        assert!(json.contains(r#""autostartEnabled":true"#));

        let back: HostToUiMessage = serde_json::from_str(&json).unwrap();
        assert_eq!(back, msg);
    }

    #[test]
    fn host_control_messages_roundtrip() {
        let msgs = [
            HostToUiMessage::ShowPopup {
                anchor: Some(AnchorRect {
                    left: 100,
                    top: 1030,
                    right: 260,
                    bottom: 1078,
                    scale: 1.25,
                }),
                snapshot: None,
                is_refreshing: None,
                switching_account_id: None,
                last_error_message: None,
                color_levels: None,
                show_context_bar: None,
                session_context: None,
            },
            HostToUiMessage::HidePopup,
            HostToUiMessage::ShowDashboard,
            HostToUiMessage::ShowAppearance {
                anchor: None,
                autostart_enabled: Some(true),
            },
            HostToUiMessage::Shutdown,
        ];

        for msg in msgs {
            let json = serde_json::to_string(&msg).unwrap();
            let decoded: HostToUiMessage = serde_json::from_str(&json).unwrap();
            assert_eq!(decoded, msg);
        }
    }

    #[test]
    fn ui_to_host_messages_roundtrip_csharp_json() {
        let cases = [
            (
                r#"{"type":"hello","mode":"popup"}"#,
                UiToHostMessage::Hello {
                    mode: Some("popup".into()),
                },
            ),
            (r#"{"type":"refresh"}"#, UiToHostMessage::Refresh),
            (
                r#"{"type":"switch_account","accountId":"acc-42"}"#,
                UiToHostMessage::SwitchAccount {
                    account_id: "acc-42".into(),
                },
            ),
            (r#"{"type":"open_dashboard"}"#, UiToHostMessage::OpenDashboard),
            (r#"{"type":"config_changed"}"#, UiToHostMessage::ConfigChanged),
            (
                r#"{"type":"set_autostart","enabled":true}"#,
                UiToHostMessage::SetAutostart { enabled: true },
            ),
            (
                r#"{"type":"popup_hover","inside":true}"#,
                UiToHostMessage::PopupHover { inside: true },
            ),
            (
                r#"{"type":"popup_visibility","visible":false}"#,
                UiToHostMessage::PopupVisibility { visible: false },
            ),
        ];

        for (raw, expected) in cases {
            let decoded: UiToHostMessage = serde_json::from_str(raw).unwrap();
            assert_eq!(decoded, expected);

            let serialized = serde_json::to_string(&expected).unwrap();
            let reparsed: UiToHostMessage = serde_json::from_str(&serialized).unwrap();
            assert_eq!(reparsed, expected);
        }
    }

    #[test]
    fn external_provider_snapshot_roundtrips_json() {
        let mut snap = ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::Ready,
            None,
        );
        snap.email = Some("dev@example.com".into());
        snap.subscription_tier = Some("plus".into());
        snap.five_hour = Some(QuotaWindow {
            id: "codex-5h".into(),
            label: "5h".into(),
            percentage: 92,
            reset_at: Some("2026-12-08T18:00:00Z".into()),
            is_exhausted: false,
        });
        snap.weekly = Some(QuotaWindow {
            id: "codex-weekly".into(),
            label: "Week".into(),
            percentage: 74,
            reset_at: Some("2026-12-12T06:00:00Z".into()),
            is_exhausted: false,
        });
        snap.extra_windows.push(QuotaWindow {
            id: "sonnet".into(),
            label: "Sonnet".into(),
            percentage: 80,
            reset_at: None,
            is_exhausted: false,
        });
        snap.reset_credits_available = Some(2);
        snap.last_synced_at = Some("2026-12-08T15:00:00Z".into());

        assert!(snap.is_visible());
        assert!(snap.has_quotas());

        let json = serde_json::to_string(&snap).unwrap();
        assert!(json.contains(r#""provider":"codex""#));
        assert!(json.contains(r#""displayName":"Codex""#));
        assert!(json.contains(r#""resetCreditsAvailable":2"#));

        let decoded: ExternalProviderSnapshot = serde_json::from_str(&json).unwrap();
        assert_eq!(decoded, snap);

        let hidden = ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::NotInstalled,
            None,
        );
        assert!(!hidden.is_visible());
        assert!(!hidden.has_quotas());
    }
}
