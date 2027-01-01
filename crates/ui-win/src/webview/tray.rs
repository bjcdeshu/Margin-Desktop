use super::{shell::Signal, TrayAction};
use tao::event_loop::EventLoopProxy;
use tray_icon::{
    menu::{Menu, MenuEvent, MenuItem, PredefinedMenuItem},
    Icon, MouseButton, TrayIcon, TrayIconBuilder, TrayIconEvent,
};
pub(super) fn create(
    proxy: EventLoopProxy<Signal>,
) -> Result<TrayIcon, Box<dyn std::error::Error>> {
    let menu = Menu::new();
    for (id, label) in [
        ("quick", "快捷翻译 (Ctrl+Alt+T)"),
        ("region", "屏幕框选直译 (Alt+S)"),
        ("settings", "Margin Studio 设置"),
        ("toggle", "暂停/恢复划词与三击空格"),
        ("quit", "退出"),
    ] {
        if id == "quit" {
            menu.append(&PredefinedMenuItem::separator())?;
        }
        menu.append(&MenuItem::with_id(id, label, true, None))?;
    }
    let p = proxy.clone();
    MenuEvent::set_event_handler(Some(move |e: MenuEvent| {
        let action = match e.id.0.as_str() {
            "quick" => TrayAction::Quick,
            "region" => TrayAction::Region,
            "settings" => TrayAction::Settings,
            "toggle" => TrayAction::TogglePause,
            "quit" => TrayAction::Quit,
            _ => return,
        };
        let _ = p.send_event(Signal::Tray(action));
    }));
    TrayIconEvent::set_event_handler(Some(move |e: TrayIconEvent| {
        if matches!(
            e,
            TrayIconEvent::DoubleClick {
                button: MouseButton::Left,
                ..
            }
        ) {
            let _ = proxy.send_event(Signal::Tray(TrayAction::Quick));
        }
    }));
    let mut rgba = vec![];
    for y in 0i32..32 {
        for x in 0i32..32 {
            let corner = (x - 15).abs().saturating_sub(8).max(0).pow(2)
                + (y - 15).abs().saturating_sub(8).max(0).pow(2);
            let mark = (8..24).contains(&y)
                && ((7..10).contains(&x)
                    || (21..24).contains(&x)
                    || ((8..23).contains(&x) && (y - 16 + (x - 15).abs()).abs() <= 2));
            rgba.extend(if corner > 49 {
                [0, 0, 0, 0]
            } else if mark {
                [221, 177, 111, 255]
            } else {
                [22, 25, 34, 255]
            });
        }
    }
    Ok(TrayIconBuilder::new()
        .with_icon(Icon::from_rgba(rgba, 32, 32)?)
        .with_tooltip("Margin Desktop")
        .with_menu(Box::new(menu))
        .with_menu_on_left_click(false)
        .build()?)
}
