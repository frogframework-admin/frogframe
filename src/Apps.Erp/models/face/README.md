# ESS face models (optional)

Put the same two ONNX files the ESS app bundles here:

- `face_detection_yunet_2023mar.onnx` (OpenCV Zoo, MIT)
- `face_recognition_sface_2021dec_int8.onnx` (OpenCV Zoo, Apache-2.0)

Download them with `scripts/download-face-models.ps1 -Target <this folder>` from the ESS repository. They are copied to
`models/face` next to `Apps.Erp.dll` on build and publish. Another folder can be set with `Ess:Face:ModelDir`.

With the models present, the server:

- recomputes the face template from the registration photos (so the stored template always belongs to the photos HR
  verifies), and
- recomputes the face score from every attendance photo and flags the punch for HR review when it does not match.

Without them, face verification relies on the score sent by the app only.
