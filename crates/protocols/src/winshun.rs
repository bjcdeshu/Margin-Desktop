//! JSON-RPC 2.0 over UTF-8 NDJSON. RPC ids and launcher query ids are independent.
pub use crate::pipe_ipc::write_line;
use margin_contract::HotkeySettings;
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
pub const QUERY_BUDGET_MS: u64 = 8800;
pub const PARTIAL_THROTTLE_MS: u64 = 160;

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct RpcRequest {
    pub jsonrpc: String,
    #[serde(
        default,
        skip_serializing_if = "Option::is_none",
        deserialize_with = "explicit_id"
    )]
    pub id: Option<Value>,
    pub method: String,
    #[serde(default)]
    pub params: Value,
}
fn explicit_id<'de, D: serde::Deserializer<'de>>(d: D) -> Result<Option<Value>, D::Error> {
    Value::deserialize(d).map(Some)
}
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(untagged)]
pub enum RpcResponse {
    Result {
        jsonrpc: String,
        id: Value,
        result: Value,
    },
    Error {
        jsonrpc: String,
        id: Value,
        error: RpcError,
    },
}
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct RpcError {
    pub code: i32,
    pub message: String,
}
#[derive(Debug, Clone, Serialize, Deserialize, Default)]
#[serde(default, rename_all = "camelCase")]
pub struct Query {
    pub query_id: Value,
    pub command: String,
    pub text: String,
}
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PartialItems {
    pub query_id: Value,
    pub items: Vec<Value>,
    pub replace: bool,
}
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Cancel {
    pub query_id: Value,
}
#[derive(Debug, Clone, Serialize, Deserialize, Default)]
#[serde(default)]
pub struct Execute {
    pub action: String,
    pub item: Value,
    pub text: String,
}
impl Execute {
    pub fn effective_action(&self) -> &str {
        if matches!(
            self.action.to_ascii_lowercase().as_str(),
            "" | "default" | "enter"
        ) {
            self.item["id"].as_str().unwrap_or_default()
        } else {
            &self.action
        }
    }
    pub fn handoff(&self) -> Option<Handoff> {
        serde_json::from_value(self.item["data"].clone()).ok()
    }
    pub fn copy_effects(&self) -> Value {
        let text = self.item["copy"]
            .as_str()
            .filter(|s| !s.is_empty())
            .or_else(|| self.item["data"]["translated"].as_str())
            .unwrap_or_default();
        if text.is_empty() {
            json!({"effects":[]})
        } else {
            json!({"effects":[{"type":"copy","text":text},{"type":"hide"}]})
        }
    }
}
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Handoff {
    pub source: String,
    pub translated: String,
    pub target_lang: String,
    pub route: String,
    #[serde(default)]
    pub partial: bool,
}
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct TrayAction {
    pub id: String,
}
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(tag = "method", content = "params")]
pub enum Method {
    #[serde(rename = "initialize")]
    Initialize(Value),
    #[serde(rename = "query")]
    Query(Query),
    #[serde(rename = "query/partial")]
    Partial(PartialItems),
    #[serde(rename = "cancel")]
    Cancel(Cancel),
    #[serde(rename = "execute", alias = "action")]
    Execute(Execute),
    #[serde(rename = "tray/action", alias = "menu")]
    TrayAction(TrayAction),
    #[serde(rename = "trayMenu")]
    TrayMenu(Value),
    #[serde(
        rename = "settings/open",
        alias = "showSettings",
        alias = "openSettings"
    )]
    SettingsOpen(Value),
    #[serde(rename = "settingsChanged")]
    SettingsChanged(Value),
    #[serde(rename = "appearance")]
    Appearance(Value),
    #[serde(rename = "details")]
    Details(Value),
    #[serde(rename = "shutdown")]
    Shutdown(Value),
}
impl RpcRequest {
    pub fn decode(&self) -> serde_json::Result<Method> {
        serde_json::from_value(json!({"method":self.method,"params":self.params}))
    }
}

pub fn parse_line(line: &str) -> serde_json::Result<RpcRequest> {
    let req: RpcRequest = serde_json::from_str(line.trim_start_matches('\u{feff}'))?;
    if req.jsonrpc != "2.0"
        || req.method.is_empty()
        || matches!(
            req.id,
            Some(Value::Array(_) | Value::Object(_) | Value::Bool(_))
        )
        || !matches!(req.params, Value::Null | Value::Object(_) | Value::Array(_))
    {
        return Err(serde::de::Error::custom("Invalid Request"));
    }
    Ok(req)
}
pub fn serialize_line(msg: &impl Serialize) -> serde_json::Result<String> {
    let mut line = serde_json::to_string(msg)?;
    line.push('\n');
    Ok(line)
}
pub fn result(id: Value, payload: Value) -> Value {
    json!({"jsonrpc":"2.0","id":id,"result":payload})
}
pub fn initialize_result(id: Value) -> Value {
    result(id, json!({"protocolVersion":"1","name":"Margin Desktop"}))
}
/// A budget-limited handoff must never be treated as a finished, cacheable translation.
pub fn query_result(id: Value, items: Vec<Value>) -> Value {
    let complete = items.first().is_some_and(|row| {
        row["id"] == "t" && row["partial"] == false && row["data"]["partial"] == false
    });
    result(id, json!({"items":items,"cache":if complete{60}else{0}}))
}
pub fn error(id: Value, code: i32, message: &str) -> Value {
    json!({"jsonrpc":"2.0","id":id,"error":{"code":code,"message":message}})
}
pub fn notification(method: &str, params: Value) -> Value {
    json!({"jsonrpc":"2.0","method":method,"params":params})
}
pub fn partial(query_id: Value, items: Vec<Value>) -> Value {
    notification(
        "query/partial",
        json!({"queryId":query_id,"items":items,"replace":true}),
    )
}
pub fn progress(query_id: Value, route: &str) -> Value {
    notification(
        "winshun/progress",
        json!({"queryId":query_id,"text":format!("Margin 正在译写 · {route}")}),
    )
}
pub fn hotkeys(keys: &[String]) -> Value {
    let keys: Vec<_> = keys
        .iter()
        .map(|k| k.trim())
        .filter(|k| {
            !matches!(
                k.to_ascii_lowercase().as_str(),
                "" | "off" | "none" | "关闭快捷键"
            )
        })
        .collect();
    notification("winshun/hotkeys", json!({"keys":keys}))
}
fn item(id: &str, title: &str, subtitle: &str, valid: bool) -> Value {
    json!({"id":id,"title":title,"subtitle":subtitle,"icon":"icon.png","valid":valid})
}
pub fn translation_item(
    source: &str,
    translated: &str,
    target_lang: &str,
    subtitle: &str,
    partial: bool,
) -> Value {
    let translated = translated.trim();
    let collapsed = translated.split_whitespace().collect::<Vec<_>>().join(" ");
    let mut title: String = collapsed.chars().take(180).collect();
    if title.len() < collapsed.len() {
        title.push('…')
    }
    let mut row = item("t", &title, subtitle, true);
    row["copy"] = json!(translated);
    row["partial"] = json!(partial);
    row["actions"] = json!([{"id":"open-card","title":"在译文卡片中展开","key":"Ctrl+Enter"},{"id":"open-quick","title":"在快捷翻译窗打开","key":"Shift+Enter"}]);
    row["data"] = json!({"source":source,"translated":translated,"targetLang":target_lang,"route":subtitle,"partial":partial});
    row
}
pub fn tray_menu(h: &HotkeySettings, hooks: bool) -> Value {
    json!({"items":[
        {"id":"region","title":format!("屏幕框选直译 / OCR\t{}",h.region_translate)},
        {"id":"quick","title":format!("打开快捷翻译窗\t{}",h.quick_window)},
        {"id":"last-card","title":"显示上次译文卡片"}, {},
        {"id":"toggle-hooks","title":"启用桌面划词与三击空格","checked":hooks}, {},
        {"id":"settings","title":"Margin Studio 设置与配置导入…"}
    ]})
}
pub fn control_hub_items(filter: &str, h: &HotkeySettings, route: &str, hooks: bool) -> Vec<Value> {
    let q = filter.trim().to_lowercase();
    [
        (
            item(
                "hub-quick",
                &format!("打开快捷翻译窗 ({})", h.quick_window),
                &format!("双栏对照译写与剪贴板图文直译 · 当前通道：{route}"),
                true,
            ),
            "quick window 快捷 窗口 翻译窗 双栏 ctrl+alt+t",
        ),
        (
            item(
                "hub-region",
                &format!("屏幕框选直译 / 视觉精翻 ({})", h.region_translate),
                "内存零剪贴板污染截图 · Win11 离线 OCR + 多模态大模型精翻",
                true,
            ),
            "region capture ocr vision 框选 截图 屏幕 视觉 alt+s",
        ),
        (
            item(
                "hub-settings",
                "打开 Margin Studio 设置与配置导入",
                "管理 AI 通道、DPAPI 加密密钥、领域术语表与浏览器自动避让",
                true,
            ),
            "settings studio config import 设置 配置 导入 术语 通道 模型",
        ),
        (
            item(
                "hub-toggle",
                if hooks {
                    "暂停 桌面划词与三击空格"
                } else {
                    "恢复 桌面划词与三击空格"
                },
                if hooks {
                    "当前状态：运行中"
                } else {
                    "当前状态：已暂停"
                },
                true,
            ),
            "toggle pause resume enable disable 暂停 恢复 开关 划词 空格 triple",
        ),
    ]
    .into_iter()
    .filter(|(row, k)| {
        k.contains(&q)
            || ["title", "subtitle"].iter().any(|key| {
                row[key]
                    .as_str()
                    .unwrap_or_default()
                    .to_lowercase()
                    .contains(&q)
            })
    })
    .map(|(row, _)| row)
    .collect()
}
#[derive(Debug)]
pub enum QueryPlan {
    Items(Vec<Value>),
    Translate { source: String, append_hub: bool },
}
impl Query {
    pub fn plan(&self, h: &HotkeySettings, route: &str, hooks: bool) -> Option<QueryPlan> {
        let q = self.text.trim();
        let hub = match self.command.to_ascii_lowercase().as_str() {
            "m" | "margin" => true,
            "" | "tr" | "fy" | "mtr" => false,
            _ => return None,
        };
        if hub {
            let rows = control_hub_items(q, h, route, hooks);
            if !rows.is_empty() {
                return Some(QueryPlan::Items(rows));
            }
        }
        if q.is_empty() {
            let mut rows = vec![item(
                "empty",
                "输入要翻译的词句或段落…",
                &format!("当前通道：{route} · Enter 复制译文 · Ctrl+Enter 展开译文卡片"),
                false,
            )];
            rows.extend(control_hub_items("", h, route, hooks).into_iter().take(2));
            return Some(QueryPlan::Items(rows));
        }
        Some(QueryPlan::Translate {
            source: q.into(),
            append_hub: hub,
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn methods_and_handoff() {
        for (method, params) in [
            ("cancel", json!({"queryId":"q"})),
            ("tray/action", json!({"id":"toggle-hooks"})),
            ("settings/open", json!({})),
            ("shutdown", Value::Null),
        ] {
            let msg = notification(method, params);
            let wire = serialize_line(&msg).unwrap();
            let req = parse_line(&wire).unwrap();
            assert!(req.decode().is_ok());
        }
        for partial in [true, false] {
            let row = translation_item("x", "译文", "zh-CN", "demo", partial);
            let msg = notification("execute", json!({"action":"open-card","item":row}));
            let req = parse_line(&serialize_line(&msg).unwrap()).unwrap();
            let Method::Execute(action) = req.decode().unwrap() else {
                panic!()
            };
            assert_eq!(action.effective_action(), "open-card");
            assert_eq!(action.handoff().unwrap().partial, partial);
            assert_eq!(
                query_result(json!(2), vec![row])["result"]["cache"],
                if partial { 0 } else { 60 }
            );
        }
    }
    #[test]
    fn rpc() {
        for cmd in ["tr", "fy", "mtr", "m", "margin"] {
            let wire = serialize_line(&json!({"jsonrpc":"2.0","id":9,"method":"query",
                "params":{"command":cmd,"queryId":"Q","text":"小测试"}}))
            .unwrap();
            let r = parse_line(&wire).unwrap();
            assert_eq!(r.id, Some(json!(9)));
            let Method::Query(q) = r.decode().unwrap() else {
                panic!()
            };
            assert!(matches!(
                q.plan(&HotkeySettings::default(), "", true),
                Some(QueryPlan::Translate { .. })
            ));
        }
        let row = translation_item("test", "a\nb", "en", "route", true);
        let msg = partial(json!(7), vec![row]);
        let l = serialize_line(&msg).unwrap();
        assert_eq!(l.lines().count(), 1);
        let req = parse_line(&l).unwrap();
        assert!(req.id.is_none());
        assert_eq!(req.params["items"][0]["id"], "t");
        assert_eq!(req.params["items"][0]["copy"], "a\nb");
        assert_eq!(req.params["items"][0]["data"]["partial"], true);
        assert!(matches!(req.decode(), Ok(Method::Partial(_))));
        assert_eq!(
            control_hub_items("ocr", &HotkeySettings::default(), "", true)[0]["id"],
            "hub-region"
        );
    }
}
