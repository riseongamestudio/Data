# Acceptance Data.Cloud

Người bảo trì dùng các script này trong project thử riêng, không copy vào game. Project cài Cloud/dependencies qua manifest, Odin và `testables: ["com.riseon.data.cloud"]`.

Người bảo trì gọi `python -I tools/cloud_acceptance.py --tooling <UPM-checkout> --project <project-thử> --unity <Unity.exe> --stage prepare`, rồi lần lượt `setup`, `fixture`, `edit`, `play`, `compile`, giữ `--tooling` ở mỗi stage. Tooling cần `riseon.unity_process` và `UnityLifetime.cs`. Prepare chỉ ghi file fixture mới và từ chối đè file có sẵn; setup tạo Debug/Cloud settings; fixture Apply key test Data.Cloud. Mọi lượt Unity dùng helper chung; stage capture dùng D3D11 trên desktop ẩn. Logs/ảnh nằm cạnh project thử, receipt ở `<log>.process.json` và log vật lý riêng từng invocation.

Người bảo trì chạy compile để kiểm script Player Android/iOS. Stage này không build IL2CPP/native app hoặc chứng minh cloud có tài khoản; kiểm native cần Play/tester/signing và iCloud container đúng của project test.

Người bảo trì iOS chạy probe riêng bằng `python -I tools/apple_cloud_probe.py --host <Mac-SSH> --key <SSH-key> --output <output> --remote /Volumes/SSD/BuildCache/impl1204/datacloud/<lượt> --runtime <simulator-runtime>`. Probe compile bridge simulator/iphoneos, tạo simulator riêng, giữ callback GameKit bằng fault injection và phát identity notification; không đăng nhập hay gọi cloud thật. Probe tự shutdown/xóa simulator của lượt đó và giữ `evidence/native-wire.json` cùng log compile. Đây không thay kiểm iCloud có tài khoản hoặc Unity IL2CPP.

Người bảo trì đặt biến môi trường `RISEON_CLOUD_APPLE_WIRE` tới JSON native đó trước stage `edit` để kiểm từ NSError đã qua bridge, NativeWire, manager đến reconnect. Các ca này được skip rõ khi thiếu JSON; các ca manager còn lại không cần Mac. Fixture settings có hai key, gồm một tên dài, để dev soát ảnh 300/360 px.
