use std::{env, fs, path::PathBuf};

fn main() {
    // The tray starts the app window, which requires elevation: running elevated too avoids a UAC prompt on every click.
    // RAMSWEEP_AS_INVOKER=1 builds a non-elevated tray, for trying it from a normal shell.
    println!("cargo:rerun-if-env-changed=RAMSWEEP_AS_INVOKER");
    let level = if env::var_os("RAMSWEEP_AS_INVOKER").is_some() {
        "asInvoker"
    } else {
        "requireAdministrator"
    };
    println!("cargo:rustc-link-arg-bins=/MANIFEST:EMBED");
    println!("cargo:rustc-link-arg-bins=/MANIFESTUAC:level='{level}'");

    // The app's own translations (src/Resources/Localization), embedded so both always show the same texts
    let dir = PathBuf::from(env::var("CARGO_MANIFEST_DIR").unwrap())
        .join("../../src/Resources/Localization");
    println!("cargo:rerun-if-changed={}", dir.display());

    let mut files: Vec<PathBuf> = fs::read_dir(&dir)
        .unwrap()
        .map(|entry| entry.unwrap().path())
        .filter(|path| path.extension().is_some_and(|ext| ext == "json"))
        .collect();
    files.sort();

    let mut code = String::from("pub const LANGUAGES: &[(&str, &str)] = &[\n");
    for path in files {
        let name = path.file_stem().unwrap().to_str().unwrap();
        code += &format!(
            "    ({name:?}, include_str!({:?})),\n",
            fs::canonicalize(&path).unwrap()
        );
    }
    code += "];\n";

    fs::write(
        PathBuf::from(env::var("OUT_DIR").unwrap()).join("languages.rs"),
        code,
    )
    .unwrap();
}
