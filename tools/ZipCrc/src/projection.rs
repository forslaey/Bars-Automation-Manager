use serde::{Deserialize, Serialize};
use serde_json::value::RawValue;
use std::{io::{Cursor, Write}, slice};

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
struct Metadata<'a> {
    #[serde(borrow)]
    channel_version: &'a RawValue,
    #[serde(default, borrow, skip_serializing_if = "Option::is_none", deserialize_with = "present")]
    release_type: Option<&'a RawValue>,
    #[serde(default, borrow, skip_serializing_if = "Option::is_none", deserialize_with = "present")]
    support_phase: Option<&'a RawValue>,
    #[serde(default, borrow, skip_serializing_if = "Option::is_none", deserialize_with = "present")]
    latest_release_date: Option<&'a RawValue>,
    #[serde(default, borrow, skip_serializing_if = "Option::is_none", deserialize_with = "present")]
    eol_date: Option<&'a RawValue>,
    #[serde(borrow)]
    releases: Vec<Release<'a>>,
}

fn present<'de, D: serde::Deserializer<'de>>(d: D) -> Result<Option<&'de RawValue>, D::Error> {
    <&RawValue>::deserialize(d).map(Some)
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
struct Release<'a> {
    #[serde(default, borrow, skip_serializing_if = "Option::is_none", deserialize_with = "component")]
    runtime: Option<Component<'a>>,
    #[serde(default, borrow, skip_serializing_if = "Option::is_none", deserialize_with = "component")]
    aspnetcore_runtime: Option<Component<'a>>,
}

fn component<'de, D: serde::Deserializer<'de>>(d: D) -> Result<Option<Component<'de>>, D::Error> {
    Component::deserialize(d).map(Some)
}

#[derive(Serialize, Deserialize)]
struct Component<'a> {
    #[serde(borrow)]
    version: &'a RawValue,
    #[serde(borrow)]
    files: Vec<&'a RawValue>,
}

// Preserve the original JSON tokens for validation by ScanPages, including explicit nulls.
#[derive(Serialize, Deserialize)]
struct BundlePage<'a> {
    #[serde(borrow)]
    _embedded: Listing<'a>,
}

#[derive(Serialize, Deserialize)]
struct Listing<'a> {
    #[serde(borrow)]
    total: &'a RawValue,
    #[serde(default, borrow, skip_serializing_if = "Option::is_none", deserialize_with = "present")]
    offset: Option<&'a RawValue>,
    #[serde(default, borrow, skip_serializing_if = "Option::is_none", deserialize_with = "present")]
    limit: Option<&'a RawValue>,
    #[serde(borrow)]
    items: Vec<ListedFile<'a>>,
}

#[derive(Serialize, Deserialize)]
struct ListedFile<'a> {
    #[serde(borrow)]
    path: &'a RawValue,
    #[serde(borrow)]
    r#type: &'a RawValue,
    #[serde(default, borrow, skip_serializing_if = "Option::is_none", deserialize_with = "present")]
    size: Option<&'a RawValue>,
    #[serde(default, borrow, skip_serializing_if = "Option::is_none", deserialize_with = "present")]
    sha256: Option<&'a RawValue>,
}

fn project_page(data: &[u8], target: &mut [u8]) -> Option<i32> {
    let page: BundlePage<'_> = serde_json::from_slice(data).ok()?;
    if page._embedded.items.len() > 100 { return None; }
    let mut writer = Cursor::new(target);
    serde_json::to_writer(&mut writer, &page).ok()?;
    Some(writer.position() as i32)
}

#[no_mangle]
pub unsafe extern "C" fn bars_bundle_page(
    bytes: *const u8, length: u32, output: *mut u8, capacity: u32,
) -> i32 {
    if bytes.is_null() || output.is_null() || length > 32 * 1024 * 1024 { return -1; }
    project_page(slice::from_raw_parts(bytes, length as usize),
                 slice::from_raw_parts_mut(output, capacity as usize)).unwrap_or(-1)
}

#[test]
fn listing_keeps_pagination_and_exact_sizes() {
    let mut out = [0; 512];
    let input = br#"{"_embedded":{"total":2,"offset":0,"limit":100,"items":[{"type":"dir","path":"a"},{"type":"file","path":"b","size":9007199254740993,"sha256":null,"unused":5}]}}"#;
    let n = project_page(input, &mut out).unwrap() as usize;
    let page: serde_json::Value = serde_json::from_slice(&out[..n]).unwrap();
    let items = &page["_embedded"]["items"];
    assert_eq!(page["_embedded"]["limit"], 100);
    assert_eq!(items[0]["type"], "dir");
    assert_eq!(items[1]["size"].as_u64(), Some(9007199254740993));
    assert!(items[1].get("sha256").unwrap().is_null());
    assert!(items[1].get("unused").is_none());
    assert!(project_page(input, &mut out[..8]).is_none());
    assert!(project_page(br#"{"_embedded":{"items":[]}}"#, &mut out).is_none());
    assert!(project_page(br#"{"_embedded":{"total":1,"total":2,"items":[]}}"#, &mut out).is_none());
}

#[derive(Deserialize)]
struct Candidate<'a> {
    rid: &'a str,
    name: &'a str,
}

fn project_metadata(data: &[u8], target: &mut [u8]) -> Option<i32> {
    let mut metadata: Metadata<'_> = serde_json::from_slice(data).ok()?;
    for package in metadata.releases.iter_mut().flat_map(|release|
        release.runtime.iter_mut().chain(release.aspnetcore_runtime.iter_mut())) {
        let mut files = Vec::new();
        for &file in &package.files {
            let candidate: Candidate<'_> = serde_json::from_str(file.get()).ok()?;
            let suffix = &candidate.name.as_bytes()[candidate.name.len().saturating_sub(4)..];
            if matches!(candidate.rid, "win-x64" | "win-x86") && suffix.eq_ignore_ascii_case(b".exe") {
                files.push(file);
            }
        }
        package.files = files;
    }
    let mut writer = Cursor::new(target);
    serde_json::to_writer(&mut writer, &metadata).ok()?;
    Some(writer.position() as i32)
}

#[no_mangle]
pub unsafe extern "C" fn bars_metadata_project(
    bytes: *const u8,
    length: u32,
    output: *mut u8,
    capacity: u32,
) -> i32 {
    let data = slice::from_raw_parts(bytes, length as usize);
    let target = slice::from_raw_parts_mut(output, capacity as usize);
    project_metadata(data, target).unwrap_or(-1)
}

#[no_mangle]
pub unsafe extern "C" fn bars_pe_icon(
    bytes: *const u8,
    length: u32,
    output: *mut u8,
    capacity: u32,
) -> i32 {
    icon(slice::from_raw_parts(bytes, length as usize), slice::from_raw_parts_mut(output, capacity as usize))
        .unwrap_or(-1)
}

fn icon(image: &[u8], output: &mut [u8]) -> Option<i32> {
    let pe = pelite::PeFile::from_bytes(image).ok()?;
    let resources = pe.resources().ok()?;
    let (name, icon) = resources.icons().next()?.ok()?;
    // A single icon group leaves Windows free to choose its best image for the requested size.
    if resources.icons().nth(1).is_some() {
        return None;
    }
    use pelite::resources::Name;
    if resources.find_resources(&[Name::GROUP_ICON, name]).ok()?.entries().count() != 1 {
        return None;
    }
    let entries = icon.entries();
    if entries.is_empty() || entries.len() > 256 {
        return None;
    }
    let images = entries.iter().map(|e| {
        let kind = Name::Id(u32::from(pelite::image::RT_ICON));
        if resources.find_resources(&[kind, Name::Id(u32::from(e.nId))]).ok()?.entries().count() != 1 {
            return None;
        }
        icon.image(e.nId).ok()
    }).collect::<Option<Vec<_>>>()?;
    let mut writer = Cursor::new(output);
    writer.write_all(&[0, 0, 1, 0]).ok()?;
    writer.write_all(&(entries.len() as u16).to_le_bytes()).ok()?;
    let mut offset = 6 + 16 * entries.len() as u32;
    for (entry, chunk) in entries.iter().zip(&images) {
        let size = u32::try_from(chunk.len()).ok()?;
        writer.write_all(&[entry.bWidth, entry.bHeight, entry.bColorCount, 0]).ok()?;
        writer.write_all(&entry.wPlanes.to_le_bytes()).ok()?;
        writer.write_all(&entry.wBitCount.to_le_bytes()).ok()?;
        writer.write_all(&size.to_le_bytes()).ok()?;
        writer.write_all(&offset.to_le_bytes()).ok()?;
        offset = offset.checked_add(size)?;
    }
    for data in images {
        writer.write_all(data).ok()?;
    }
    Some(writer.position() as i32)
}
