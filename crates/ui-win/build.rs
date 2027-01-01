use std::{
    env,
    fmt::Write,
    fs,
    path::{Path, PathBuf},
};
fn scan(root: &Path, dir: &Path, out: &mut Vec<(String, &'static str, PathBuf)>) {
    for entry in fs::read_dir(dir).expect("read web assets") {
        let entry = entry.unwrap();
        let ty = entry.file_type().unwrap();
        let path = entry.path();
        if ty.is_dir() {
            scan(root, &path, out);
            continue;
        }
        if !ty.is_file() {
            continue;
        }
        let name = path
            .strip_prefix(root)
            .unwrap()
            .to_str()
            .unwrap()
            .replace('\\', "/");
        if name.split('/').any(|s| s.starts_with('.')) {
            continue;
        }
        if name.contains("mock-host") {
            continue;
        }
        let mime = match path
            .extension()
            .and_then(|s| s.to_str())
            .unwrap_or_default()
        {
            "html" if name == "index.html" => "text/html; charset=utf-8",
            "css" => "text/css; charset=utf-8",
            "js" | "mjs" => "text/javascript; charset=utf-8",
            "woff2" => "font/woff2",
            "woff" => "font/woff",
            "svg" => "image/svg+xml",
            "png" => "image/png",
            "webp" => "image/webp",
            "jpg" | "jpeg" => "image/jpeg",
            "ico" => "image/x-icon",
            _ => continue,
        };
        out.push((format!("/{name}"), mime, path));
    }
}
fn main() {
    println!("cargo:rerun-if-changed=../../web-ui/dist");
    let root = Path::new("../../web-ui/dist");
    let mut table = String::from("pub static ASSETS: &[(&str,&str,&[u8])] = &[\n");
    if root.join("index.html").is_file() {
        let root = root.canonicalize().unwrap();
        let mut assets = vec![];
        scan(&root, &root, &mut assets);
        assets.sort();
        for (key, mime, path) in assets {
            writeln!(
                &mut table,
                "({key:?},{mime:?},include_bytes!({:?})),",
                path.to_str().unwrap()
            )
            .unwrap();
        }
    } else {
        table.push_str(r#"("/index.html","text/html; charset=utf-8",b"<!doctype html><html lang=en><meta charset=utf-8><title>Margin</title><body>Margin UI is being built.</body></html>"),"#);
    }
    table.push_str("];");
    fs::write(
        PathBuf::from(env::var_os("OUT_DIR").unwrap()).join("embedded_assets.rs"),
        table,
    )
    .unwrap()
}
