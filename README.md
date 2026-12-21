# qcbh-mod

Mod MelonLoader (Il2Cpp) cho Quần Công Bát Hoang trên Android: chuyển mod PC sang Android, cài và quản lý ngay trong game.

## Cách dùng

1. Chép mod PC (thư mục hoặc file zip) vào `files/MelonLoader/Mods/PC_Mods/`.
2. Mở game, bấm nút nổi **Mod** (kéo để đổi chỗ).
3. Tab **Giải nén**: giải nén các file zip trong PC_Mods.
4. Tab **Chuyển đổi**: bấm **Port** để chuyển bundle sang Android, rồi **Cài** để chép vào `ModExportData`.
5. Thoát hẳn game rồi mở lại để game nạp mod.
6. Tab **Đã cài**: **Tắt/Bật** hoặc **Gỡ** mod (Gỡ phải bấm 2 lần).

## Tab Cài đặt

| Nút | Tác dụng |
|---|---|
| Giảm ảnh | Thu nhỏ ảnh lớn khi game nạp (512 / 1024 / 2048 / Gốc) để đỡ tốn RAM |
| Tự sửa hồng | Material mất shader được gán shader thay thế có sẵn trong game |
| Tách alpha WebM | Sửa nền đen của chân dung động (video WebM có alpha). Cần Port lại mod có video |
| Chỉ giảm ảnh mod | Chỉ giảm ảnh của mod trong `ModExportData`, không đụng ảnh gốc của game |
| Xóa PC sau port | Tự xóa bản PC sau khi port thành công |
| Đổi ảnh DXT5→ETC2 | Lúc port, đổi ảnh DXT5 (chân dung động, sprite…) sang ETC2 RGBA8 để máy Android không phải giải nén sang RGBA32 (đỡ RAM, đỡ hồng/đen). Port lâu hơn; cần Port lại mod |

Cài đặt lưu trong `files/MelonLoader/MyQcbhMod.cfg`, nhật ký trong `MyQcbhMod.log`. Thay đổi cần thoát hẳn game rồi mở lại.

## Ghi chú

- Mod cần `M_Framework` (có DLL) thì không port được.
- Video alpha tách ra nằm trong `files/MelonLoader/MyQcbhAlpha/<tên mod>/`.
- Chưa làm: BC7 và DXT1 lúc port; ảnh DXT5 nằm trong file (không ở .resS) cũng chưa đổi.

## Bản cho APK có ModBridge (mod gốc của game)

APK có sẵn bảng quản lý mod riêng (ModBridge, hook "Quản lý Mod") nạp mod theo định dạng của game
(`MOD_xxx/ModCode/dll/MOD_xxx.dll`, lớp `ModMain`), không nạp qua `MelonLoader/Mods`.
Dự án `MOD_QcbhMod.csproj` (cùng với `ModMain.cs`, `MelonShim.cs`) build cùng mã với bản MelonLoader, chỉ thay lớp MelonLoader bằng `MelonShim.cs`
và nạp qua `ModMain.cs` (giao diện IMGUI chạy bằng một component chèn thêm).

1. Chạy GitHub Actions, tải artifact **MOD_QcbhMod-package** (đã gói sẵn `ModCode/dll`, `ModExportData.cache`, `ModProjectPreview.png`).
2. Trong game: bảng Mod của APK → **Nhập ZIP** (hoặc **Nhập thư mục**) → **Áp dụng & khởi động lại**.
3. Sau khi vào game, nút nổi **Mod** của qcbh-mod xuất hiện. PC_Mods nằm ở `files/MelonLoader/Mods/PC_Mods` (tự tạo), nhật ký ở `files/MelonLoader/MOD_QcbhMod.shim.log` và `MyQcbhMod.log`.

Lưu ý: `ModExportData.cache` lấy từ mod hook mẫu (mod chỉ có mã, không có dữ liệu). Trình quản lý của APK có thể có chính sách chọn mod hoặc tự dọn thư mục mod không do nó quản lý; nếu mod không lên, gửi `MOD_QcbhMod.shim.log` và `ModBridge/managed.log`.

Mẹo up bằng điện thoại: không cần thư mục. Mọi file đều ở thư mục gốc; thư viện game (`*.dll` trong `libs/`) để trong `libs/` hoặc để thẳng ở thư mục gốc đều build được. File `build.yml` ở gốc chỉ là bản sao để dán vào `.github/workflows/build.yml`.
