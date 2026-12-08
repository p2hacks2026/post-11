// KomariMacLink: この Mac の画面を PICO(KomariAR アプリ)へ送る小さな常駐アプリ。
//
//  - Mac の各ディスプレイを ScreenCaptureKit で取り込み、H.264 にして TCP で送る
//  - PICO 側の「+ Display」で仮想ディスプレイを増やす(Mac からは本物のモニターが増えたように見える)
//  - PICO 側で画面をつまむと、その位置でクリック / ドラッグする
//
// つなぎ方: USB なら adb reverse(このアプリが自動で設定する)、同じ Wi-Fi なら UDP の呼びかけで PICO が見つける。
// 必要な許可: 画面収録(必須)、アクセシビリティ(PICO 側からクリックする場合)。
//
// 通信(すべてビッグエンディアン): [種類 u8][予備 u8][フラグ u16][ディスプレイ ID u32][長さ u32] + 本体
import Cocoa
import ScreenCaptureKit
import VideoToolbox
import Network

let kPort: UInt16 = 47800          // TCP: 映像と操作
let kBeaconPort: UInt16 = 47801    // UDP: Wi-Fi で見つけてもらうための呼びかけ
let kMaxCaptureWidth = 1920        // これより広いディスプレイは縮めて送る(PICO 側のコピー負荷を抑える)
let kFramesPerSecond: Int32 = 60
let kMaxVirtualDisplays = 4
let kVirtualCountKey = "virtualDisplayCount"

enum Msg {
    static let displays: UInt8 = 1       // Mac → PICO: ディスプレイ一覧(JSON)
    static let video: UInt8 = 2          // Mac → PICO: H.264(Annex B)。フラグ bit0 = キーフレーム
    static let addDisplay: UInt8 = 16    // PICO → Mac: 仮想ディスプレイを増やす
    static let removeDisplay: UInt8 = 17 // PICO → Mac: 仮想ディスプレイを消す
    static let pointer: UInt8 = 18       // PICO → Mac: [操作 u8][x f32][y f32](x, y は 0〜1)
    static let keyframe: UInt8 = 19      // PICO → Mac: キーフレームを送り直してほしい
}

let logURL = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/KomariMacLink.log")
func log(_ text: String) {
    let line = "\(Date()) \(text)\n"
    FileHandle.standardError.write(line.data(using: .utf8)!)
    if let handle = try? FileHandle(forWritingTo: logURL) {
        handle.seekToEndOfFile()
        handle.write(line.data(using: .utf8)!)
        try? handle.close()
    } else {
        try? line.data(using: .utf8)!.write(to: logURL)
    }
}

// ----------------------------------------------------------------------
// 1 枚のディスプレイ: 取り込み → H.264
// ----------------------------------------------------------------------

final class DisplayStream: NSObject, SCStreamOutput, SCStreamDelegate {
    let displayID: CGDirectDisplayID
    let width: Int
    let height: Int
    /// H.264 の 1 フレーム分ができるたびに呼ばれる(取り込み用のキュー上)。
    var onPacket: ((Data, Bool) -> Void)?
    var onStopped: (() -> Void)?

    // 送信が詰まったときの間引き(メインスレッドだけが触る)
    var dropping = false
    var lastKeyframeRequest = Date.distantPast

    private let queue: DispatchQueue
    private var stream: SCStream?
    private var session: VTCompressionSession?
    private var forceKeyframe = true
    private var lastBuffer: CVPixelBuffer?

    init(displayID: CGDirectDisplayID, width: Int, height: Int) {
        self.displayID = displayID
        self.width = width
        self.height = height
        queue = DispatchQueue(label: "komari.capture.\(displayID)")
    }

    func start(display: SCDisplay) {
        let config = SCStreamConfiguration()
        config.width = width
        config.height = height
        config.pixelFormat = kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange
        config.minimumFrameInterval = CMTime(value: 1, timescale: kFramesPerSecond)
        config.queueDepth = 5
        config.showsCursor = true
        config.colorMatrix = CGDisplayStream.yCbCrMatrix_ITU_R_709_2
        config.colorSpaceName = CGColorSpace.sRGB

        let stream = SCStream(filter: SCContentFilter(display: display, excludingWindows: []), configuration: config, delegate: self)
        do {
            try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: queue)
        } catch {
            log("display \(displayID): addStreamOutput failed: \(error)")
            return
        }
        self.stream = stream
        stream.startCapture { [displayID] error in
            if let error { log("display \(displayID): startCapture failed: \(error)") }
        }
    }

    func stop() {
        onPacket = nil
        onStopped = nil
        stream?.stopCapture { _ in }
        stream = nil
        queue.async {
            if let session = self.session {
                VTCompressionSessionInvalidate(session)
                self.session = nil
            }
            self.lastBuffer = nil
        }
    }

    /// 次のフレームをキーフレームにする。画面が止まっていても、最後の絵を送り直す。
    func requestKeyframe() {
        queue.async {
            self.forceKeyframe = true
            if let buffer = self.lastBuffer {
                self.encode(buffer)
            }
        }
    }

    func stream(_ stream: SCStream, didOutputSampleBuffer sampleBuffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .screen, sampleBuffer.isValid else { return }
        // 画面に変化が無いときは「idle」のフレームが来る(絵は入っていない)。
        guard let attachments = CMSampleBufferGetSampleAttachmentsArray(sampleBuffer, createIfNecessary: false) as? [[SCStreamFrameInfo: Any]],
              let rawStatus = attachments.first?[.status] as? Int,
              SCFrameStatus(rawValue: rawStatus) == .complete,
              let buffer = sampleBuffer.imageBuffer else { return }
        lastBuffer = buffer
        encode(buffer)
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        log("display \(displayID): capture stopped: \(error.localizedDescription)")
        let callback = onStopped
        DispatchQueue.main.async { callback?() }
    }

    private func encode(_ buffer: CVPixelBuffer) {
        if session == nil {
            session = makeSession()
        }
        guard let session else { return }

        var properties: CFDictionary?
        if forceKeyframe {
            forceKeyframe = false
            properties = [kVTEncodeFrameOptionKey_ForceKeyFrame: true] as CFDictionary
        }
        let time = CMClockGetTime(CMClockGetHostTimeClock())
        VTCompressionSessionEncodeFrame(session, imageBuffer: buffer, presentationTimeStamp: time, duration: .invalid,
                                        frameProperties: properties, infoFlagsOut: nil) { [weak self] status, _, sample in
            guard status == noErr, let sample, let self else { return }
            self.emit(sample)
        }
    }

    private func makeSession() -> VTCompressionSession? {
        var created: VTCompressionSession?
        // 低遅延のレート制御(1 フレーム入れたらすぐ 1 フレーム出る)。使えない環境では通常のエンコーダーにする。
        let lowLatency = [kVTVideoEncoderSpecification_EnableLowLatencyRateControl: true] as CFDictionary
        for specification in [lowLatency, nil] as [CFDictionary?] {
            let status = VTCompressionSessionCreate(allocator: nil, width: Int32(width), height: Int32(height),
                                                    codecType: kCMVideoCodecType_H264, encoderSpecification: specification,
                                                    imageBufferAttributes: nil, compressedDataAllocator: nil,
                                                    outputCallback: nil, refcon: nil, compressionSessionOut: &created)
            if status == noErr, created != nil { break }
        }
        guard let session = created else {
            log("display \(displayID): could not create the H.264 encoder")
            return nil
        }

        // 文字が読めるよう多めに: 1 画素あたり毎秒 8 bit(1920x1080 で約 16 Mbps)。
        let bitRate = min(width * height * 8, 24_000_000)
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_RealTime, value: kCFBooleanTrue)
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_AllowFrameReordering, value: kCFBooleanFalse)
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_ProfileLevel, value: kVTProfileLevel_H264_High_AutoLevel)
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_AverageBitRate, value: bitRate as CFNumber)
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_ExpectedFrameRate, value: kFramesPerSecond as CFNumber)
        // キーフレームは大きいので、頼まれたときだけ送る。
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_MaxKeyFrameInterval, value: 36000 as CFNumber)
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_ColorPrimaries, value: kCVImageBufferColorPrimaries_ITU_R_709_2)
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_TransferFunction, value: kCVImageBufferTransferFunction_ITU_R_709_2)
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_YCbCrMatrix, value: kCVImageBufferYCbCrMatrix_ITU_R_709_2)
        VTCompressionSessionPrepareToEncodeFrames(session)
        return session
    }

    /// エンコーダーの出力(長さ付きの NAL)を、デコーダーにそのまま渡せる Annex B(開始コード付き)にする。
    private func emit(_ sample: CMSampleBuffer) {
        guard let block = CMSampleBufferGetDataBuffer(sample) else { return }

        var isKeyframe = true
        if let attachments = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: false) as? [[CFString: Any]],
           let notSync = attachments.first?[kCMSampleAttachmentKey_NotSync] as? Bool {
            isKeyframe = !notSync
        }

        let startCode: [UInt8] = [0, 0, 0, 1]
        var packet = Data()

        if isKeyframe, let format = CMSampleBufferGetFormatDescription(sample) {
            // キーフレームの前に SPS / PPS を付ける(デコーダーは途中からでもここで始められる)。
            var count = 0
            CMVideoFormatDescriptionGetH264ParameterSetAtIndex(format, parameterSetIndex: 0, parameterSetPointerOut: nil,
                                                               parameterSetSizeOut: nil, parameterSetCountOut: &count, nalUnitHeaderLengthOut: nil)
            for index in 0..<count {
                var pointer: UnsafePointer<UInt8>?
                var size = 0
                let status = CMVideoFormatDescriptionGetH264ParameterSetAtIndex(format, parameterSetIndex: index, parameterSetPointerOut: &pointer,
                                                                                parameterSetSizeOut: &size, parameterSetCountOut: nil, nalUnitHeaderLengthOut: nil)
                if status == noErr, let pointer {
                    packet.append(contentsOf: startCode)
                    packet.append(pointer, count: size)
                }
            }
        }

        var totalLength = 0
        var dataPointer: UnsafeMutablePointer<CChar>?
        guard CMBlockBufferGetDataPointer(block, atOffset: 0, lengthAtOffsetOut: nil, totalLengthOut: &totalLength, dataPointerOut: &dataPointer) == noErr,
              let dataPointer else { return }
        dataPointer.withMemoryRebound(to: UInt8.self, capacity: totalLength) { bytes in
            var offset = 0
            while offset + 4 <= totalLength {
                let length = Int(bytes[offset]) << 24 | Int(bytes[offset + 1]) << 16 | Int(bytes[offset + 2]) << 8 | Int(bytes[offset + 3])
                offset += 4
                guard length > 0, offset + length <= totalLength else { break }
                packet.append(contentsOf: startCode)
                packet.append(bytes + offset, count: length)
                offset += length
            }
        }

        onPacket?(packet, isKeyframe)
    }
}

// ----------------------------------------------------------------------
// アプリ本体
// ----------------------------------------------------------------------

final class AppDelegate: NSObject, NSApplicationDelegate {
    private var statusItem: NSStatusItem!
    private let statusLine = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private let detailLine = NSMenuItem(title: "", action: nil, keyEquivalent: "")

    private var listener: NWListener?
    private var client: NWConnection?
    private var received = Data()
    private var pendingBytes = 0

    private var streams: [CGDirectDisplayID: DisplayStream] = [:]
    private var virtualDisplays: [CGVirtualDisplay] = []
    private var refreshScheduled = false
    private var refreshRetries = 0
    private var activity: NSObjectProtocol?

    private var beaconSocket: Int32 = -1
    private var lastClickTime = Date.distantPast
    private var lastClickPoint = CGPoint.zero
    private var clickCount = 1

    func applicationDidFinishLaunching(_ notification: Notification) {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.title = "PICO"
        let menu = NSMenu()
        menu.addItem(statusLine)
        menu.addItem(detailLine)
        menu.addItem(.separator())
        menu.addItem(NSMenuItem(title: "Quit KomariMacLink", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q"))
        statusItem.menu = menu
        updateStatus()

        // 許可の確認(まだなら macOS の確認ダイアログが出る)。
        if !CGPreflightScreenCaptureAccess() {
            CGRequestScreenCaptureAccess()
        }
        _ = AXIsProcessTrustedWithOptions(["AXTrustedCheckOptionPrompt": true] as CFDictionary)

        CGDisplayRegisterReconfigurationCallback({ _, flags, userInfo in
            guard let userInfo, !flags.contains(.beginConfigurationFlag) else { return }
            let delegate = Unmanaged<AppDelegate>.fromOpaque(userInfo).takeUnretainedValue()
            DispatchQueue.main.async { delegate.scheduleRefresh(after: 0.6) }
        }, Unmanaged.passUnretained(self).toOpaque())

        startListener()
        startBeacon()
        Timer.scheduledTimer(withTimeInterval: 4, repeats: true) { [weak self] _ in self?.periodic() }
        periodic()
        log("started. port \(kPort)")
    }

    func applicationWillTerminate(_ notification: Notification) {
        virtualDisplays.removeAll()
    }

    // ------------------------------------------------------------------
    // 状態表示
    // ------------------------------------------------------------------

    private func updateStatus() {
        let hasScreenAccess = CGPreflightScreenCaptureAccess()
        if !hasScreenAccess {
            statusLine.title = "Screen Recording permission is needed"
            detailLine.title = "System Settings > Privacy & Security > Screen & System Audio Recording"
            statusItem.button?.title = "PICO !"
        } else if client != nil {
            statusLine.title = "Connected: sending \(streams.count) display(s)"
            detailLine.title = AXIsProcessTrusted() ? "Hand clicks: on" : "Hand clicks: need Accessibility permission"
            statusItem.button?.title = "PICO ●"
        } else {
            statusLine.title = "Waiting for PICO (USB or same Wi-Fi)"
            detailLine.title = "Port \(kPort)"
            statusItem.button?.title = "PICO"
        }
    }

    private func periodic() {
        updateStatus()
        runAdbReverse()
        sendBeacon()
    }

    // ------------------------------------------------------------------
    // つなぐ
    // ------------------------------------------------------------------

    private func startListener() {
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        let parameters = NWParameters(tls: nil, tcp: tcp)
        parameters.allowLocalEndpointReuse = true
        do {
            let listener = try NWListener(using: parameters, on: NWEndpoint.Port(rawValue: kPort)!)
            listener.newConnectionHandler = { [weak self] connection in self?.accept(connection) }
            listener.stateUpdateHandler = { state in
                if case .failed(let error) = state { log("listener failed: \(error)") }
            }
            listener.start(queue: .main)
            self.listener = listener
        } catch {
            log("could not listen on port \(kPort): \(error)")
        }
    }

    private func accept(_ connection: NWConnection) {
        // 相手は 1 台だけ。新しくつながったら古いほうは切る。
        disconnect()
        client = connection
        received = Data()
        pendingBytes = 0
        log("PICO connected: \(connection.endpoint)")

        connection.stateUpdateHandler = { [weak self, weak connection] state in
            guard let self, let connection, self.client === connection else { return }
            switch state {
            case .failed, .cancelled:
                self.disconnect()
            default:
                break
            }
        }
        connection.start(queue: .main)
        receive(on: connection)

        activity = ProcessInfo.processInfo.beginActivity(options: [.idleDisplaySleepDisabled, .userInitiated],
                                                         reason: "Sending the screen to PICO")
        restoreVirtualDisplays()
        refreshRetries = 0
        scheduleRefresh(after: 0.3)
        updateStatus()
    }

    private func disconnect() {
        guard let connection = client else { return }
        client = nil
        connection.cancel()
        log("PICO disconnected")

        for stream in streams.values { stream.stop() }
        streams.removeAll()
        // ヘッドセットを外したあと、見えないディスプレイにウィンドウが取り残されないよう、仮想ディスプレイは消す。
        // 枚数は覚えておき、次につないだときに同じ枚数を作り直す。
        virtualDisplays.removeAll()
        if let activity {
            ProcessInfo.processInfo.endActivity(activity)
            self.activity = nil
        }
        updateStatus()
    }

    private func receive(on connection: NWConnection) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 65536) { [weak self, weak connection] data, _, isComplete, error in
            guard let self, let connection, self.client === connection else { return }
            if let data, !data.isEmpty {
                self.received.append(data)
                self.parseReceived()
            }
            if isComplete || error != nil {
                self.disconnect()
                return
            }
            self.receive(on: connection)
        }
    }

    private func parseReceived() {
        while received.count >= 12 {
            let header = [UInt8](received.prefix(12))
            let type = header[0]
            let displayID = UInt32(header[4]) << 24 | UInt32(header[5]) << 16 | UInt32(header[6]) << 8 | UInt32(header[7])
            let length = Int(header[8]) << 24 | Int(header[9]) << 16 | Int(header[10]) << 8 | Int(header[11])
            guard length >= 0, length <= 1_000_000 else {
                log("bad message length \(length)")
                disconnect()
                return
            }
            guard received.count >= 12 + length else { return }
            let payload = [UInt8](received.subdata(in: (received.startIndex + 12)..<(received.startIndex + 12 + length)))
            received.removeFirst(12 + length)
            handle(type: type, displayID: displayID, payload: payload)
        }
    }

    private func handle(type: UInt8, displayID: UInt32, payload: [UInt8]) {
        switch type {
        case Msg.addDisplay:
            addVirtualDisplay(remember: true)
        case Msg.removeDisplay:
            removeVirtualDisplay(displayID)
        case Msg.keyframe:
            streams[displayID]?.requestKeyframe()
        case Msg.pointer:
            guard payload.count >= 9 else { return }
            let x = Float(bitPattern: UInt32(payload[1]) << 24 | UInt32(payload[2]) << 16 | UInt32(payload[3]) << 8 | UInt32(payload[4]))
            let y = Float(bitPattern: UInt32(payload[5]) << 24 | UInt32(payload[6]) << 16 | UInt32(payload[7]) << 8 | UInt32(payload[8]))
            pointer(action: payload[0], displayID: displayID, x: CGFloat(x), y: CGFloat(y))
        default:
            break
        }
    }

    private func send(type: UInt8, displayID: UInt32, flags: UInt16, payload: Data) {
        guard let connection = client else { return }
        var message = Data(capacity: 12 + payload.count)
        let length = UInt32(payload.count)
        message.append(contentsOf: [type, 0, UInt8(flags >> 8), UInt8(flags & 0xff),
                                    UInt8(displayID >> 24), UInt8((displayID >> 16) & 0xff), UInt8((displayID >> 8) & 0xff), UInt8(displayID & 0xff),
                                    UInt8(length >> 24), UInt8((length >> 16) & 0xff), UInt8((length >> 8) & 0xff), UInt8(length & 0xff)])
        message.append(payload)
        let size = message.count
        pendingBytes += size
        connection.send(content: message, completion: .contentProcessed { [weak self, weak connection] _ in
            guard let self, let connection, self.client === connection else { return }
            self.pendingBytes -= size
        })
    }

    /// 映像 1 フレームを送る。回線が詰まっているときは捨て、空いたらキーフレームからやり直す。
    private func sendVideo(_ stream: DisplayStream, packet: Data, isKeyframe: Bool) {
        guard client != nil, streams[stream.displayID] === stream else { return }

        if pendingBytes > 6_000_000 {
            stream.dropping = true
        }
        if stream.dropping {
            if isKeyframe && pendingBytes < 1_500_000 {
                stream.dropping = false
            } else {
                if pendingBytes < 1_500_000, Date().timeIntervalSince(stream.lastKeyframeRequest) > 0.5 {
                    stream.lastKeyframeRequest = Date()
                    stream.requestKeyframe()
                }
                return
            }
        }
        send(type: Msg.video, displayID: stream.displayID, flags: isKeyframe ? 1 : 0, payload: packet)
    }

    // ------------------------------------------------------------------
    // ディスプレイ
    // ------------------------------------------------------------------

    private func scheduleRefresh(after delay: TimeInterval) {
        guard client != nil, !refreshScheduled else { return }
        refreshScheduled = true
        DispatchQueue.main.asyncAfter(deadline: .now() + delay) { [weak self] in
            guard let self else { return }
            self.refreshScheduled = false
            self.refreshDisplays()
        }
    }

    private func refreshDisplays() {
        guard client != nil else { return }
        guard CGPreflightScreenCaptureAccess() else {
            // 許可が出るまで待つ(許可したあとはアプリの再起動が必要なことが多い)。
            sendDisplayList()
            scheduleRefresh(after: 2)
            return
        }

        SCShareableContent.getExcludingDesktopWindows(false, onScreenWindowsOnly: false) { [weak self] content, error in
            DispatchQueue.main.async {
                guard let self, self.client != nil else { return }
                if let error {
                    log("could not list displays: \(error.localizedDescription)")
                    self.scheduleRefresh(after: 2)
                    return
                }
                self.apply(displays: content?.displays ?? [])
            }
        }
    }

    private func activeDisplayIDs() -> [CGDirectDisplayID] {
        var ids = [CGDirectDisplayID](repeating: 0, count: 16)
        var count: UInt32 = 0
        CGGetActiveDisplayList(UInt32(ids.count), &ids, &count)
        return Array(ids.prefix(Int(count)))
    }

    private func apply(displays: [SCDisplay]) {
        let active = activeDisplayIDs()
        var missing = false

        for (id, stream) in streams where !active.contains(id) {
            stream.stop()
            streams[id] = nil
        }

        for id in active where streams[id] == nil {
            guard let display = displays.first(where: { $0.displayID == id }) else {
                missing = true   // 作ったばかりの仮想ディスプレイは、少し遅れて一覧に出てくる
                continue
            }
            let (width, height) = captureSize(for: id)
            let stream = DisplayStream(displayID: id, width: width, height: height)
            stream.onPacket = { [weak self, weak stream] packet, isKeyframe in
                DispatchQueue.main.async {
                    guard let self, let stream else { return }
                    self.sendVideo(stream, packet: packet, isKeyframe: isKeyframe)
                }
            }
            stream.onStopped = { [weak self, weak stream] in
                guard let self, let stream, self.streams[stream.displayID] === stream else { return }
                stream.stop()
                self.streams[stream.displayID] = nil
                self.scheduleRefresh(after: 1)
            }
            streams[id] = stream
            stream.start(display: display)
            log("display \(id): sending \(width)x\(height)")
        }

        sendDisplayList()
        updateStatus()

        if missing && refreshRetries < 10 {
            refreshRetries += 1
            scheduleRefresh(after: 0.7)
        } else {
            refreshRetries = 0
        }
    }

    private func captureSize(for id: CGDirectDisplayID) -> (Int, Int) {
        var width = CGDisplayPixelsWide(id)
        var height = CGDisplayPixelsHigh(id)
        if let mode = CGDisplayCopyDisplayMode(id) {
            width = mode.pixelWidth
            height = mode.pixelHeight
        }
        if width > kMaxCaptureWidth {
            height = Int((Double(height) * Double(kMaxCaptureWidth) / Double(width)).rounded())
            width = kMaxCaptureWidth
        }
        // H.264(4:2:0)は偶数の大きさが必要。
        return (max(width & ~1, 2), max(height & ~1, 2))
    }

    private func sendDisplayList() {
        let main = CGMainDisplayID()
        var virtualNumber = 0
        var otherNumber = 1
        var entries: [[String: Any]] = []
        for id in activeDisplayIDs() {
            guard let stream = streams[id] else { continue }
            let bounds = CGDisplayBounds(id)
            let isVirtual = virtualDisplays.contains { $0.displayID == id }
            var name = "Mac"
            if isVirtual {
                virtualNumber += 1
                name = "Virtual \(virtualNumber)"
            } else if id != main {
                otherNumber += 1
                name = "Display \(otherNumber)"
            }
            entries.append([
                "id": Int(id), "name": name, "w": stream.width, "h": stream.height,
                "isVirtual": isVirtual, "isMain": id == main,
                // Mac 側の並び(ポイント単位、左上が原点)。PICO 側の最初の置き場所を決めるのに使う。
                "x": Int(bounds.origin.x), "y": Int(bounds.origin.y),
            ])
        }
        let root: [String: Any] = [
            "displays": entries,
            "screenAccess": CGPreflightScreenCaptureAccess(),
            "canClick": AXIsProcessTrusted(),
            "canAdd": virtualDisplays.count < kMaxVirtualDisplays,
        ]
        if let data = try? JSONSerialization.data(withJSONObject: root) {
            send(type: Msg.displays, displayID: 0, flags: 0, payload: data)
        }
    }

    // ------------------------------------------------------------------
    // 仮想ディスプレイ
    // ------------------------------------------------------------------

    private func restoreVirtualDisplays() {
        let wanted = min(UserDefaults.standard.integer(forKey: kVirtualCountKey), kMaxVirtualDisplays)
        while virtualDisplays.count < wanted {
            if !addVirtualDisplay(remember: false) { break }
        }
    }

    @discardableResult
    private func addVirtualDisplay(remember: Bool) -> Bool {
        guard virtualDisplays.count < kMaxVirtualDisplays else { return false }
        let index = virtualDisplays.count

        let descriptor = CGVirtualDisplayDescriptor()
        descriptor.setDispatchQueue(DispatchQueue.main)
        descriptor.name = "Komari Display \(index + 1)"
        descriptor.maxPixelsWide = 1920
        descriptor.maxPixelsHigh = 1080
        descriptor.sizeInMillimeters = CGSize(width: 598, height: 336)   // 27 インチ相当
        descriptor.vendorID = 0x4b4f
        descriptor.productID = 0x4d4c
        // 番号を固定しておくと、macOS が並び順(システム設定 > ディスプレイ > 配置)を覚えてくれる。
        descriptor.serialNum = UInt32(0x100 + index)

        guard let display = CGVirtualDisplay(descriptor: descriptor) else {
            log("could not create a virtual display")
            return false
        }
        let settings = CGVirtualDisplaySettings()
        settings.hiDPI = 0
        // 既定は 1920x1080。文字が小さければ システム設定 > ディスプレイ で下の解像度を選べる。
        settings.modes = [
            CGVirtualDisplayMode(width: 1920, height: 1080, refreshRate: 60),
            CGVirtualDisplayMode(width: 1600, height: 900, refreshRate: 60),
            CGVirtualDisplayMode(width: 1280, height: 720, refreshRate: 60),
        ]
        guard display.apply(settings) else {
            log("could not apply settings to the virtual display")
            return false
        }

        virtualDisplays.append(display)
        if remember {
            UserDefaults.standard.set(virtualDisplays.count, forKey: kVirtualCountKey)
        }
        log("virtual display added: \(display.displayID)")
        refreshRetries = 0
        scheduleRefresh(after: 0.6)
        return true
    }

    private func removeVirtualDisplay(_ id: CGDirectDisplayID) {
        guard let index = virtualDisplays.firstIndex(where: { $0.displayID == id }) else { return }
        streams[id]?.stop()
        streams[id] = nil
        virtualDisplays.remove(at: index)   // 参照を手放すとディスプレイが消える
        UserDefaults.standard.set(virtualDisplays.count, forKey: kVirtualCountKey)
        log("virtual display removed: \(id)")
        scheduleRefresh(after: 0.6)
    }

    // ------------------------------------------------------------------
    // PICO 側からのクリック / ドラッグ
    // ------------------------------------------------------------------

    private func pointer(action: UInt8, displayID: CGDirectDisplayID, x: CGFloat, y: CGFloat) {
        guard AXIsProcessTrusted(), streams[displayID] != nil else { return }
        let bounds = CGDisplayBounds(displayID)
        let point = CGPoint(x: bounds.origin.x + min(max(x, 0), 1) * (bounds.width - 1),
                            y: bounds.origin.y + min(max(y, 0), 1) * (bounds.height - 1))

        let type: CGEventType
        switch action {
        case 1:
            type = .leftMouseDown
            // 同じ場所を続けて押したらダブルクリックにする。
            let now = Date()
            let near = abs(point.x - lastClickPoint.x) < 12 && abs(point.y - lastClickPoint.y) < 12
            clickCount = (now.timeIntervalSince(lastClickTime) < 0.5 && near) ? clickCount + 1 : 1
            lastClickTime = now
            lastClickPoint = point
        case 2: type = .leftMouseUp
        case 3: type = .leftMouseDragged
        default: type = .mouseMoved
        }

        guard let event = CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: point, mouseButton: .left) else { return }
        if action == 1 || action == 2 {
            event.setIntegerValueField(.mouseEventClickState, value: Int64(clickCount))
        }
        event.post(tap: .cghidEventTap)
    }

    // ------------------------------------------------------------------
    // USB(adb reverse)と Wi-Fi(呼びかけ)
    // ------------------------------------------------------------------

    private lazy var adbPath: String? = {
        var candidates = ["/opt/homebrew/bin/adb", "/usr/local/bin/adb",
                          NSHomeDirectory() + "/Library/Android/sdk/platform-tools/adb"]
        let hub = "/Applications/Unity/Hub/Editor"
        if let versions = try? FileManager.default.contentsOfDirectory(atPath: hub) {
            for version in versions.sorted().reversed() {
                candidates.append("\(hub)/\(version)/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb")
            }
        }
        return candidates.first { FileManager.default.isExecutableFile(atPath: $0) }
    }()

    /// USB でつないだ PICO から「127.0.0.1:ポート」でこの Mac に届くようにする。つなぎ直しに備えて定期的に呼ぶ。
    private func runAdbReverse() {
        guard client == nil, let adbPath else { return }
        DispatchQueue.global(qos: .utility).async {
            let process = Process()
            process.executableURL = URL(fileURLWithPath: adbPath)
            process.arguments = ["reverse", "tcp:\(kPort)", "tcp:\(kPort)"]
            process.standardOutput = FileHandle.nullDevice
            process.standardError = FileHandle.nullDevice
            try? process.run()
            process.waitUntilExit()
        }
    }

    private func startBeacon() {
        beaconSocket = socket(AF_INET, SOCK_DGRAM, 0)
        var enable: Int32 = 1
        setsockopt(beaconSocket, SOL_SOCKET, SO_BROADCAST, &enable, socklen_t(MemoryLayout<Int32>.size))
    }

    /// 同じネットワークの PICO に「ここにいる」と知らせる。
    private func sendBeacon() {
        guard client == nil, beaconSocket >= 0 else { return }
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = kBeaconPort.bigEndian
        address.sin_addr.s_addr = INADDR_BROADCAST
        let message = Array("KOMARI_MACLINK \(kPort)".utf8)
        withUnsafePointer(to: &address) { pointer in
            pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) { generic in
                _ = sendto(beaconSocket, message, message.count, 0, generic, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
    }
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()
