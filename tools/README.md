# Kiểm module Debug

Người bảo trì truyền `--hiddendesk <UPM>/tools/hiddendesk/hiddendesk.ps1` từ checkout/bundle tooling có `riseon.unity_process` và `UnityLifetime.cs`. Mọi phase, kể cả createProject và headless, dùng cùng helper quản lý lifetime, log riêng từng invocation và desktop ẩn, giữ Licensing Client dùng chung. Receipt đầy đủ ở `<output>-reports/unity-invocations/<id>/process.json`, bản tra cứu ở `<log>.process.json`; lỗi UPM/IPC trả 126, timeout trả 124 và làm phase thất bại. Người phát hành cập nhật pin public sau khi tooling được phát hành; không pin commit local chưa push.

Người kiểm Data.Cloud truyền thêm `--tooling <UPM checkout>` cho `cloud_acceptance.py` ở mọi stage; capture dùng D3D11 trên desktop ẩn, các stage khác dùng headless qua cùng helper.

Người bảo trì chạy Python 3.11+, Unity 6000.3.19f1 có Android/iOS và Odin hợp lệ trên Windows:

```powershell
python tools/test-debug-module.py --unity '<Unity.exe>' --odin-source '<Sirenix>' --hiddendesk '<UPM>/tools/hiddendesk/hiddendesk.ps1' --local-root '<thư mục repo RiseOn>' --output '<temp>/debug-core-without' --package Core --debug without
```

Người kiểm đổi `--debug with` cho Debug 3.0.1; thêm `--package Cloud` để kiểm cả Core và Cloud. Cloud dùng `--debug with` hoặc `--debug unsupported`: fixture chỉ đổi metadata Debug 3.0.1 thành 4.0.0 trong LocalPackages để kiểm gate, không tuyên bố hỗ trợ API Debug 4. Auth ngoài repo này vẫn phụ thuộc Debug và chưa gate module Debug theo package; profile Cloud thật không thể vắng Debug. Người kiểm riêng module Cloud vắng Debug dùng `--package Cloud --debug without --auth-without-debug-fixture`: chỉ bản chép Auth loại thư mục lệnh Debug và dependency manifest; source Auth lõi giữ nguyên. Báo cáo `auth-fixture.json` ghi rõ phần loại. Đây là fixture cô lập dependency ngoài phạm vi, không phải consumer Auth nguyên bản; repo Auth không bị sửa. Core `without` từ chối dependency closure còn kéo Debug.

Người kiểm thêm `--no-odin` trong output mới để kiểm chỉ còn lỗi Requirements dự kiến; thêm `--extra-source <path>` để kiểm package đồng thời. Script chép source ra LocalPackages, giữ logs/XML/compile JSON ở `<output>-reports`, mỗi process timeout 600 giây. Tests dùng HiddenDesk `-batchmode -force-d3d11`; compile dùng batchmode không đồ họa. Script kiểm Editor và player Android/iOS: Debug modules chỉ có trong Editor khi đúng major; player mặc định không có DEBUG_TOOLS nên không chứa modules.

Người vận hành CI cung cấp runner `self-hosted, Windows, riseon-unity`, `RISEON_UNITY`, `RISEON_ODIN_SOURCE`, `RISEON_HIDDENDESK`, `RISEON_SOURCE_ROOT` (closure repo RiseOn đúng revision cần kiểm). Workflow kiểm Core presence/absence, Cloud với Debug thật, Cloud vắng Debug bằng fixture Auth và Cloud major gate, cùng hai profile Odin. Cấu hình workflow không chứng minh job GitHub đã chạy. Consumer registry cần kiểm riêng sau khi version mới được served. Tests managed không thay bằng chứng native hoặc nghe/đồng bộ trên thiết bị.

Người kiểm thêm `--phase compile --debug-tools` để xác nhận Debug modules có mặt trong player Android/iOS khi bật DEBUG_TOOLS và Debug đúng major; vắng/sai major vẫn bị loại.

Người kiểm giữ skip riêng cho Achievement fault explicit (chạy process riêng) và chín ca Data.Cloud native Apple wire cần bằng chứng thiết bị riêng. Parser chỉ chấp nhận những skip đã liệt kê với 0 failed/inconclusive và ít nhất một test passed, kể cả khi Unity/NUnit gắn trạng thái tổng `Skipped:Ignored`; skip khác làm job thất bại. Chi tiết nằm trong XML và `.summary.json`, không tính native skip là đã kiểm.

Profile `--debug-tools` là fixture CompilePlayerScripts với đúng bộ symbol Tester do DebugBuild.BuildPlayer(Tester) đưa vào compiler: DEBUG_BUILD_TESTER, DEBUG_TOOLS, DEBUG_REQUEST_ADAPTER. Không chỉ đặt riêng DEBUG_TOOLS vì đó là tổ hợp không hợp lệ với Debug. Fixture không gọi build native hay bỏ qua validator của build adapter; không xem nó là kiểm native BuildPlayer/IL2CPP.

Người kiểm thêm `--graphics` nếu Unity headless crash lúc thoát: các phase kiểm chạy D3D11 trên HiddenDesk, không đưa cửa sổ lên desktop người dùng. CI có Odin dùng chế độ này; không Odin vẫn kiểm Requirements bằng batchmode không đồ họa. Một exit crash vẫn làm job thất bại, không đổi thành pass vì có report.
