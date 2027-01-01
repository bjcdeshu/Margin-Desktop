use std::{env, fs, path::PathBuf};

fn main() {
    println!("cargo:rerun-if-changed=app.manifest");
    println!("cargo:rerun-if-changed=../../plugin/icon.png");

    if env::var("CARGO_CFG_TARGET_OS").as_deref() != Ok("windows") {
        return;
    }

    let manifest = fs::read("app.manifest").expect("read crates/app/app.manifest");
    let icon_png = fs::read("../../plugin/icon.png").ok();
    let res = build_win32_res(&manifest, icon_png.as_deref());

    let out = PathBuf::from(env::var_os("OUT_DIR").expect("OUT_DIR")).join("margin_app.res");
    fs::write(&out, res).expect("write margin_app.res");
    println!("cargo:rustc-link-arg={}", out.display());
}

fn push_record(out: &mut Vec<u8>, kind: u16, id: u16, data: &[u8]) {
    out.extend_from_slice(&(data.len() as u32).to_le_bytes());
    out.extend_from_slice(&32u32.to_le_bytes());
    let mem_flags: u16 = if kind == 0 { 0 } else { 0x1030 };
    for word in [
        0xffffu16, kind, 0xffffu16, id, 0, 0, mem_flags, 0, 0, 0, 0, 0,
    ] {
        out.extend_from_slice(&word.to_le_bytes());
    }
    out.extend_from_slice(data);
    while out.len() % 4 != 0 {
        out.push(0);
    }
}

fn build_win32_res(manifest: &[u8], icon_png: Option<&[u8]>) -> Vec<u8> {
    let mut out = Vec::new();
    // Required null resource header
    push_record(&mut out, 0, 0, &[]);
    // RT_MANIFEST (24), CREATEPROCESS_MANIFEST_RESOURCE_ID (1)
    push_record(&mut out, 24, 1, manifest);

    // Optional PNG-compressed RT_ICON (3) + RT_GROUP_ICON (14) supported natively on Vista/Win10/Win11
    if let Some(png) = icon_png {
        if png.len() >= 24 && &png[..8] == b"\x89PNG\r\n\x1a\n" {
            let w = u32::from_be_bytes([png[16], png[17], png[18], png[19]]);
            let h = u32::from_be_bytes([png[20], png[21], png[22], png[23]]);
            let w_byte = if w >= 256 { 0u8 } else { w as u8 };
            let h_byte = if h >= 256 { 0u8 } else { h as u8 };

            push_record(&mut out, 3, 1, png);

            let mut group = Vec::with_capacity(20);
            group.extend_from_slice(&[0, 0, 1, 0, 1, 0]); // reserved, type=icon, count=1
            group.push(w_byte);
            group.push(h_byte);
            group.push(0); // color count
            group.push(0); // reserved
            group.extend_from_slice(&1u16.to_le_bytes()); // planes
            group.extend_from_slice(&32u16.to_le_bytes()); // bpp
            group.extend_from_slice(&(png.len() as u32).to_le_bytes());
            group.extend_from_slice(&1u16.to_le_bytes()); // icon resource id = 1
            push_record(&mut out, 14, 1, &group);
        }
    }
    out
}
