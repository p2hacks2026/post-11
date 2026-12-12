package com.komariar.maclink;

import android.graphics.Rect;
import android.media.Image;
import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaFormat;
import android.os.SystemClock;
import android.util.Log;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.HashSet;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;

/**
 * Mac の画面を受け取る側。Mac で動いている KomariMacLink.app につなぎ、H.264 の映像をデコードして
 * Unity が読めるダイレクトバッファ(Y 面 + UV 面)に置く。
 *
 * Vulkan では SurfaceTexture / 外部テクスチャが使えないので、デコード結果を CPU のバッファで受け取り、
 * Unity 側で 2 枚のテクスチャ(Y と UV)に流し込んでシェーダーで RGB にする。
 *
 * つなぐ先: 127.0.0.1(USB + adb reverse)の Mac だけ。Wi-Fi で Mac の呼びかけ(UDP)を聞くのは
 * setWifiDiscovery(true) にしたときだけ(フリー Wi-Fi で知らない Mac に勝手につながらないよう、既定は切)。
 * 通信の形式は Mac 側の main.swift の先頭を参照。
 */
public class KomariMacLink {
    private static final String TAG = "KomariMacLink";

    private static final int TYPE_DISPLAYS = 1;
    private static final int TYPE_VIDEO = 2;
    private static final int TYPE_ADD_DISPLAY = 16;
    private static final int TYPE_REMOVE_DISPLAY = 17;
    private static final int TYPE_POINTER = 18;
    private static final int TYPE_KEYFRAME = 19;
    private static final int TYPE_SET_MODE = 20;
    private static final int TYPE_ARRANGE = 21;

    private final int port;
    private volatile boolean running = true;
    private volatile boolean connected;
    private volatile String beaconHost;
    private volatile boolean wifiDiscovery;
    private volatile boolean connectedOverWifi;
    private final Object beaconLock = new Object();
    private volatile String displaysJson = "";
    private volatile int displaysVersion;

    private final Object sendLock = new Object();
    private DataOutputStream output;
    private volatile Socket socket;
    private DatagramSocket beaconSocket;
    private final ExecutorService sender = Executors.newSingleThreadExecutor();
    private final ConcurrentHashMap<Integer, Display> displays = new ConcurrentHashMap<>();

    public KomariMacLink(int port) {
        this.port = port;
        new Thread(this::connectLoop, "KomariMacLink-net").start();
    }

    // ------------------------------------------------------------------
    // Unity から呼ぶもの
    // ------------------------------------------------------------------

    public boolean isConnected() {
        return connected;
    }

    /** ディスプレイ一覧が変わるたびに増える番号。 */
    public int getDisplaysVersion() {
        return displaysVersion;
    }

    public String getDisplaysJson() {
        return displaysJson;
    }

    /** そのディスプレイの映像の受け口。無ければ null。 */
    public Display getDisplay(int id) {
        return displays.get(id);
    }

    public void addDisplay() {
        send(TYPE_ADD_DISPLAY, 0, null);
    }

    /** 仮想ディスプレイを、そのディスプレイの隣に増やす。direction: 0 = 右, 1 = 左, 2 = 上, 3 = 下。 */
    public void addDisplayBeside(int id, int direction) {
        send(TYPE_ADD_DISPLAY, id, new byte[] { (byte) direction });
    }

    public void removeDisplay(int id) {
        send(TYPE_REMOVE_DISPLAY, id, null);
    }

    /** action: 0 = 移動, 1 = 押す, 2 = 離す, 3 = ドラッグ。x, y は画面の左上を 0、右下を 1 とした位置。 */
    public void sendPointer(int id, int action, float x, float y) {
        ByteBuffer payload = ByteBuffer.allocate(9);
        payload.put((byte) action).putFloat(x).putFloat(y);
        send(TYPE_POINTER, id, payload.array());
    }

    /** そのディスプレイの解像度を変える(Mac が対応している大きさだけ効く)。 */
    public void setMode(int id, int width, int height) {
        ByteBuffer payload = ByteBuffer.allocate(4);
        payload.putShort((short) width).putShort((short) height);
        send(TYPE_SET_MODE, id, payload.array());
    }

    /**
     * Mac 側の並びを変える。op: 0 = other の隣へ移す(direction: 0 = 右, 1 = 左, 2 = 上, 3 = 下), 1 = other と入れ替える。
     */
    public void arrange(int id, int op, int other, int direction) {
        ByteBuffer payload = ByteBuffer.allocate(6);
        payload.put((byte) op).put((byte) direction).putInt(other);
        send(TYPE_ARRANGE, id, payload.array());
    }

    /** Wi-Fi で Mac を探すかどうか。切ると呼びかけを聞くのをやめ、Wi-Fi でつないでいた Mac からも切る。 */
    public void setWifiDiscovery(boolean enabled) {
        synchronized (beaconLock) {
            if (enabled == wifiDiscovery) {
                return;
            }
            wifiDiscovery = enabled;
            if (enabled) {
                new Thread(this::beaconLoop, "KomariMacLink-beacon").start();
                return;
            }
            beaconHost = null;
            closeBeaconSocket();
        }
        if (connectedOverWifi) {
            closeSocket();
        }
    }

    public void destroy() {
        running = false;
        closeSocket();
        synchronized (beaconLock) {
            wifiDiscovery = false;
            closeBeaconSocket();
        }
        sender.shutdownNow();
    }

    // ------------------------------------------------------------------
    // 通信
    // ------------------------------------------------------------------

    private void send(final int type, final int displayId, final byte[] payload) {
        if (!connected) {
            return;
        }
        try {
            sender.execute(() -> {
                synchronized (sendLock) {
                    if (output == null) {
                        return;
                    }
                    try {
                        output.writeByte(type);
                        output.writeByte(0);
                        output.writeShort(0);
                        output.writeInt(displayId);
                        output.writeInt(payload != null ? payload.length : 0);
                        if (payload != null) {
                            output.write(payload);
                        }
                        output.flush();
                    } catch (Exception e) {
                        closeSocket();
                    }
                }
            });
        } catch (Exception ignored) {
            // 終了処理中
        }
    }

    private void connectLoop() {
        while (running) {
            Socket connection = tryConnect("127.0.0.1");
            String wifiHost = beaconHost;
            boolean overWifi = false;
            if (connection == null && wifiDiscovery && wifiHost != null) {
                connection = tryConnect(wifiHost);
                overWifi = connection != null;
            }
            if (connection == null) {
                sleep(1000);
                continue;
            }

            try {
                connection.setTcpNoDelay(true);
                socket = connection;
                connectedOverWifi = overWifi;
                // つなぎに行く間に Wi-Fi の探索が切られていたら、その Mac にはつながない。
                if (overWifi && !wifiDiscovery) {
                    throw new IllegalStateException("wifi discovery was turned off");
                }
                synchronized (sendLock) {
                    output = new DataOutputStream(new java.io.BufferedOutputStream(connection.getOutputStream()));
                }
                connected = true;
                Log.i(TAG, "connected to " + connection.getRemoteSocketAddress());
                readLoop(new DataInputStream(new java.io.BufferedInputStream(connection.getInputStream(), 1 << 16)));
            } catch (Exception e) {
                Log.i(TAG, "disconnected: " + e);
            }

            connected = false;
            connectedOverWifi = false;
            synchronized (sendLock) {
                output = null;
            }
            closeSocket();
            for (Display display : displays.values()) {
                display.release();
            }
            displays.clear();
            displaysJson = "";
            displaysVersion++;
            sleep(1000);
        }
    }

    private Socket tryConnect(String host) {
        Socket connection = new Socket();
        try {
            connection.connect(new InetSocketAddress(host, port), 1000);
            return connection;
        } catch (Exception e) {
            try {
                connection.close();
            } catch (Exception ignored) {
            }
            return null;
        }
    }

    private void readLoop(DataInputStream input) throws Exception {
        while (running) {
            int type = input.readUnsignedByte();
            input.readUnsignedByte();
            int flags = input.readUnsignedShort();
            int displayId = input.readInt();
            int length = input.readInt();
            if (length < 0 || length > (16 << 20)) {
                throw new IllegalStateException("bad length " + length);
            }
            byte[] payload = new byte[length];
            input.readFully(payload);

            if (type == TYPE_VIDEO) {
                Display display = displays.get(displayId);
                if (display != null) {
                    display.offer(payload, (flags & 1) != 0);
                }
            } else if (type == TYPE_DISPLAYS) {
                onDisplays(new String(payload, StandardCharsets.UTF_8));
            }
        }
    }

    private void onDisplays(String json) throws Exception {
        JSONArray list = new JSONObject(json).getJSONArray("displays");
        HashSet<Integer> present = new HashSet<>();
        for (int i = 0; i < list.length(); i++) {
            JSONObject entry = list.getJSONObject(i);
            int id = entry.getInt("id");
            present.add(id);
            Display known = displays.get(id);
            if (known != null) {
                // 解像度が変わったら、デコーダーを新しい大きさで作り直す。
                known.resize(entry.getInt("w"), entry.getInt("h"));
            } else {
                Display display = new Display(id, entry.getInt("w"), entry.getInt("h"));
                displays.put(id, display);
                display.start();
            }
        }
        for (Integer id : displays.keySet()) {
            if (!present.contains(id)) {
                Display display = displays.remove(id);
                if (display != null) {
                    display.release();
                }
            }
        }
        displaysJson = json;
        displaysVersion++;
    }

    /** Wi-Fi: Mac が流している「ここにいる」という呼びかけを聞いて、相手のアドレスを覚える。 */
    private void beaconLoop() {
        DatagramSocket listener = null;
        try {
            listener = new DatagramSocket(null);
            synchronized (beaconLock) {
                if (!wifiDiscovery || !running) {
                    return;
                }
                // 切って入れ直したとき、前の聞き手のポートを空けてから聞き始める。
                closeBeaconSocket();
                beaconSocket = listener;
            }
            listener.setReuseAddress(true);
            listener.bind(new InetSocketAddress(port + 1));
            byte[] buffer = new byte[256];
            while (running && wifiDiscovery) {
                DatagramPacket packet = new DatagramPacket(buffer, buffer.length);
                listener.receive(packet);
                String text = new String(packet.getData(), 0, packet.getLength(), StandardCharsets.UTF_8);
                if (wifiDiscovery && text.startsWith("KOMARI_MACLINK")) {
                    beaconHost = packet.getAddress().getHostAddress();
                }
            }
        } catch (Exception e) {
            if (running && wifiDiscovery) {
                Log.w(TAG, "beacon listener stopped: " + e);
            }
        } finally {
            if (listener != null) {
                listener.close();
            }
        }
    }

    /** beaconLock を持って呼ぶ。 */
    private void closeBeaconSocket() {
        if (beaconSocket != null) {
            beaconSocket.close();
            beaconSocket = null;
        }
    }

    private void closeSocket() {
        Socket current = socket;
        socket = null;
        if (current != null) {
            try {
                current.close();
            } catch (Exception ignored) {
            }
        }
    }

    private static void sleep(long milliseconds) {
        try {
            Thread.sleep(milliseconds);
        } catch (InterruptedException ignored) {
        }
    }

    // ------------------------------------------------------------------
    // 1 枚のディスプレイ: H.264 → Y 面 + UV 面
    // ------------------------------------------------------------------

    public class Display extends Thread {
        private final int id;
        private volatile int nominalWidth;
        private volatile int nominalHeight;
        private volatile boolean restart;
        private final LinkedBlockingQueue<byte[]> packets = new LinkedBlockingQueue<>();
        private volatile boolean alive = true;
        private volatile boolean waitingForKeyframe = true;
        private long lastKeyframeRequest;

        // back: デコーダーのスレッドが書く / front: Unity が読む。どちらも「Y 面(幅×高さ)+ UV 面(幅×高さ÷2)」。
        private final Object frameLock = new Object();
        private ByteBuffer back;
        private ByteBuffer front;
        private int backWidth;
        private int backHeight;
        private int frontWidth;
        private int frontHeight;
        private boolean dirty;

        Display(int id, int width, int height) {
            super("KomariMacLink-decode-" + id);
            this.id = id;
            this.nominalWidth = width;
            this.nominalHeight = height;
        }

        /**
         * 新しいフレームがあれば Unity 用のバッファへ写す。毎フレーム呼ぶ。
         * 戻り値: 0 = 変化なし, 1 = 新しいフレーム, 2 = 新しいフレームで、大きさが変わった(バッファを取り直すこと)
         */
        public int consume() {
            synchronized (frameLock) {
                if (!dirty || back == null) {
                    return 0;
                }
                int result = 1;
                if (front == null || frontWidth != backWidth || frontHeight != backHeight) {
                    front = ByteBuffer.allocateDirect(back.capacity());
                    frontWidth = backWidth;
                    frontHeight = backHeight;
                    result = 2;
                }
                back.clear();
                front.clear();
                front.put(back);
                dirty = false;
                return result;
            }
        }

        public ByteBuffer getBuffer() {
            return front;
        }

        public int getFrameWidth() {
            return frontWidth;
        }

        public int getFrameHeight() {
            return frontHeight;
        }

        void offer(byte[] packet, boolean isKeyframe) {
            if (waitingForKeyframe) {
                if (!isKeyframe) {
                    requestKeyframe();
                    return;
                }
                waitingForKeyframe = false;
            }
            // デコードが追いつかないときは、溜まった分を捨ててキーフレームからやり直す(遅れを溜めない)。
            if (packets.size() > 45) {
                packets.clear();
                waitingForKeyframe = true;
                requestKeyframe();
                return;
            }
            packets.add(packet);
        }

        private void requestKeyframe() {
            long now = SystemClock.uptimeMillis();
            if (now - lastKeyframeRequest > 500) {
                lastKeyframeRequest = now;
                send(TYPE_KEYFRAME, id, null);
            }
        }

        void release() {
            alive = false;
            interrupt();
        }

        void resize(int width, int height) {
            if (width == nominalWidth && height == nominalHeight) {
                return;
            }
            nominalWidth = width;
            nominalHeight = height;
            restart = true;
        }

        @Override
        public void run() {
            while (alive) {
                restart = false;
                packets.clear();
                waitingForKeyframe = true;
                // 途中から受け取り始めるので、最初にキーフレームを頼む。
                // 画面が止まっていると次の映像が来ないので、間隔の制限をかけずに必ず頼む。
                send(TYPE_KEYFRAME, id, null);
                decodeUntilRestart();
            }
        }

        private void decodeUntilRestart() {
            MediaCodec codec = null;
            try {
                MediaFormat format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, nominalWidth, nominalHeight);
                format.setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Flexible);
                format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1);
                format.setInteger(MediaFormat.KEY_PRIORITY, 0);
                codec = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC);
                codec.configure(format, null, null, 0);
                codec.start();

                MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
                while (alive && !restart) {
                    byte[] packet = packets.poll(8, TimeUnit.MILLISECONDS);
                    if (packet != null) {
                        int inputIndex = -1;
                        while (alive && inputIndex < 0) {
                            inputIndex = codec.dequeueInputBuffer(10000);
                            if (inputIndex < 0) {
                                drain(codec, info);
                            }
                        }
                        if (inputIndex >= 0) {
                            ByteBuffer input = codec.getInputBuffer(inputIndex);
                            input.clear();
                            input.put(packet);
                            codec.queueInputBuffer(inputIndex, 0, packet.length, SystemClock.uptimeMillis() * 1000, 0);
                        }
                    }
                    drain(codec, info);
                }
            } catch (InterruptedException ignored) {
                // release() で止められた
            } catch (Exception e) {
                Log.e(TAG, "decoder " + id + " failed: " + e);
                // 作り直す前に少し待つ(失敗を繰り返して回り続けないように)。
                KomariMacLink.sleep(500);
            } finally {
                if (codec != null) {
                    try {
                        codec.stop();
                    } catch (Exception ignored) {
                    }
                    codec.release();
                }
            }
        }

        private void drain(MediaCodec codec, MediaCodec.BufferInfo info) {
            while (alive) {
                int index = codec.dequeueOutputBuffer(info, 0);
                if (index < 0) {
                    return;
                }
                Image image = codec.getOutputImage(index);
                if (image != null) {
                    try {
                        copy(image);
                    } finally {
                        image.close();
                    }
                }
                codec.releaseOutputBuffer(index, false);
            }
        }

        /** デコード結果(端末ごとに並びが違う YUV 4:2:0)を、詰めた Y 面と UV 交互の面に写す。 */
        private void copy(Image image) {
            Rect crop = image.getCropRect();
            int width = crop.width() & ~1;
            int height = crop.height() & ~1;
            if (width <= 0 || height <= 0) {
                return;
            }
            Image.Plane[] planes = image.getPlanes();

            synchronized (frameLock) {
                if (back == null || backWidth != width || backHeight != height) {
                    back = ByteBuffer.allocateDirect(width * height * 3 / 2);
                    backWidth = width;
                    backHeight = height;
                }
                back.clear();

                // Y
                ByteBuffer y = planes[0].getBuffer();
                int yStride = planes[0].getRowStride();
                for (int row = 0; row < height; row++) {
                    int start = (crop.top + row) * yStride + crop.left;
                    y.limit(start + width);
                    y.position(start);
                    back.put(y);
                }

                // UV
                ByteBuffer u = planes[1].getBuffer();
                ByteBuffer v = planes[2].getBuffer();
                int uvStride = planes[1].getRowStride();
                int pixelStride = planes[1].getPixelStride();
                int chromaWidth = width / 2;
                int chromaHeight = height / 2;
                int chromaLeft = crop.left / 2;
                int chromaTop = crop.top / 2;

                if (pixelStride == 2) {
                    // U と V が交互に並んでいる(NV12)。U 面の行をそのまま写せる。行の最後の V だけ V 面から取る。
                    int uLimit = u.capacity();
                    for (int row = 0; row < chromaHeight; row++) {
                        int start = (chromaTop + row) * uvStride + chromaLeft * 2;
                        int end = Math.min(start + width, uLimit);
                        u.limit(end);
                        u.position(start);
                        back.put(u);
                        if (end - start < width) {
                            back.put(v.get((chromaTop + row) * uvStride + (chromaLeft + chromaWidth - 1) * 2));
                        }
                    }
                } else {
                    for (int row = 0; row < chromaHeight; row++) {
                        int start = (chromaTop + row) * uvStride + chromaLeft * pixelStride;
                        for (int column = 0; column < chromaWidth; column++) {
                            back.put(u.get(start + column * pixelStride));
                            back.put(v.get(start + column * pixelStride));
                        }
                    }
                }

                dirty = true;
            }
        }
    }
}
