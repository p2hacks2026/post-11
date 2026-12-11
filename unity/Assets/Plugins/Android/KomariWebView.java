package com.komariar.web;

import android.app.Activity;
import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Rect;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.util.Log;
import android.view.InputDevice;
import android.view.KeyCharacterMap;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;
import android.webkit.CookieManager;
import android.webkit.ValueCallback;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.FrameLayout;

import org.json.JSONObject;

import java.net.URLEncoder;
import java.nio.ByteBuffer;

/**
 * 画面には出さない WebView を、ビットマップ経由で Unity のテクスチャへ渡す。
 *
 * VR アプリでは Activity のウィンドウはヘッドセットに表示されないので、WebView はそこに置いておき、
 * 毎フレーム「ソフトウェア描画でビットマップに描く → ダイレクトバッファにコピー」した画素を Unity が読む。
 * (Vulkan なので SurfaceTexture / 外部テクスチャは使えない。その代わり動画と WebGL は映らない。)
 *
 * スレッド: Unity からの呼び出しは Unity のメインスレッド、WebView の操作はすべて UI スレッド。
 */
public class KomariWebView {
    private static final String TAG = "KomariWeb";
    private static final int FRAME_INTERVAL_MS = 33;
    private static final int IDLE_REDRAW_MS = 500;

    private final Activity activity;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final int texWidth;
    private final int texHeight;
    private final ByteBuffer pixels;
    private final Object frameLock = new Object();

    // UI スレッド専用
    private CaptureWebView webView;
    private Bitmap back;
    private Canvas backCanvas;
    private float drawScale = 1f;
    private long downTime;
    private long lastDrawTime;
    private boolean destroyed;
    private int drawCount;
    private long drawMillis;

    // frameLock で保護
    private Bitmap front;
    private boolean frontDirty;

    // Unity スレッドから読む状態
    private volatile String url = "";
    private volatile String title = "";
    private volatile int progress;
    private volatile boolean canGoBack;
    private volatile boolean canGoForward;

    /**
     * @param texWidth  Unity 側テクスチャの幅 [px]
     * @param texHeight Unity 側テクスチャの高さ [px]
     * @param cssWidth  ページから見たビューポートの幅 [CSS px]。小さいほど文字が大きく表示される
     */
    public KomariWebView(final Activity activity, final int texWidth, final int texHeight, final int cssWidth, final String initialUrl) {
        this.activity = activity;
        this.texWidth = texWidth;
        this.texHeight = texHeight;
        this.pixels = ByteBuffer.allocateDirect(texWidth * texHeight * 4);

        ui.post(new Runnable() {
            @Override
            public void run() {
                try {
                    create(cssWidth, initialUrl);
                } catch (Throwable t) {
                    Log.e(TAG, "WebView の作成に失敗", t);
                }
            }
        });
    }

    private void create(int cssWidth, String initialUrl) {
        // 端末の画面密度(PICO 4 Ultra は 4.0)に合わせてレイアウト寸法を決め、描くときにテクスチャ寸法へ縮める。
        // WebView の倍率は Context の設定を上書きしても変わらない(試した)ので、端末の値をそのまま使う。
        float density = activity.getResources().getDisplayMetrics().density;
        int layoutWidth = Math.round(cssWidth * density);
        int layoutHeight = Math.round(layoutWidth * (texHeight / (float) texWidth));
        drawScale = texWidth / (float) layoutWidth;

        back = Bitmap.createBitmap(texWidth, texHeight, Bitmap.Config.ARGB_8888);
        front = Bitmap.createBitmap(texWidth, texHeight, Bitmap.Config.ARGB_8888);
        backCanvas = new Canvas(back);

        webView = new CaptureWebView(activity);
        webView.setLayerType(View.LAYER_TYPE_SOFTWARE, null);
        webView.setBackgroundColor(Color.WHITE);
        webView.setFocusable(true);
        webView.setFocusableInTouchMode(true);
        webView.setVerticalScrollBarEnabled(true);
        webView.setHorizontalScrollBarEnabled(false);

        WebSettings settings = webView.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setDatabaseEnabled(true);
        settings.setUseWideViewPort(true);
        settings.setLoadWithOverviewMode(true);
        settings.setSupportMultipleWindows(false);
        settings.setBuiltInZoomControls(false);
        settings.setMediaPlaybackRequiresUserGesture(true);
        // "; wv" が付いていると WebView 向けの簡易ページを返すサイトがある。
        settings.setUserAgentString(settings.getUserAgentString().replace("; wv", ""));
        CookieManager.getInstance().setAcceptCookie(true);

        webView.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                String scheme = request.getUrl().getScheme();
                // intent:// や market:// など、他アプリを開くリンクは無視する。
                return !("http".equals(scheme) || "https".equals(scheme));
            }

            @Override
            public void onPageStarted(WebView view, String pageUrl, Bitmap favicon) {
                updateNavigationState(view, pageUrl);
            }

            @Override
            public void onPageFinished(WebView view, String pageUrl) {
                updateNavigationState(view, pageUrl);
                view.evaluateJavascript("JSON.stringify([innerWidth, innerHeight, devicePixelRatio])", new ValueCallback<String>() {
                    @Override
                    public void onReceiveValue(String value) {
                        Log.i(TAG, "ページ読み込み完了: [幅, 高さ, 倍率] = " + value);
                    }
                });
            }

            @Override
            public void doUpdateVisitedHistory(WebView view, String pageUrl, boolean isReload) {
                updateNavigationState(view, pageUrl);
            }

            @Override
            public void onReceivedError(WebView view, android.webkit.WebResourceRequest request, android.webkit.WebResourceError error) {
                if (request.isForMainFrame())
                    Log.w(TAG, "読み込みエラー: " + error.getDescription() + " (" + request.getUrl() + ")");
            }
        });

        webView.setWebChromeClient(new WebChromeClient() {
            @Override
            public void onReceivedTitle(WebView view, String pageTitle) {
                title = pageTitle != null ? pageTitle : "";
            }

            @Override
            public void onProgressChanged(WebView view, int newProgress) {
                progress = newProgress;
            }
        });

        activity.addContentView(webView, new FrameLayout.LayoutParams(layoutWidth, layoutHeight));
        webView.requestFocus();

        Log.i(TAG, "WebView 作成: texture " + texWidth + "x" + texHeight + ", layout " + layoutWidth + "x" + layoutHeight
                + ", density " + density);

        if (initialUrl != null && !initialUrl.isEmpty())
            webView.loadUrl(initialUrl);

        ui.postDelayed(frameTick, FRAME_INTERVAL_MS);
    }

    private void updateNavigationState(WebView view, String pageUrl) {
        url = pageUrl != null ? pageUrl : "";
        canGoBack = view.canGoBack();
        canGoForward = view.canGoForward();
    }

    private final Runnable frameTick = new Runnable() {
        @Override
        public void run() {
            if (destroyed || webView == null)
                return;

            long now = SystemClock.uptimeMillis();
            if (webView.dirty || now - lastDrawTime >= IDLE_REDRAW_MS) {
                webView.dirty = false;
                lastDrawTime = now;
                try {
                    drawFrame();
                } catch (Throwable t) {
                    Log.e(TAG, "描画に失敗", t);
                }
                drawMillis += SystemClock.uptimeMillis() - now;
                if (++drawCount == 200) {
                    Log.i(TAG, "描画 200 回の平均: " + (drawMillis / (float) drawCount) + " ms");
                    drawCount = 0;
                    drawMillis = 0;
                }
            }
            ui.postDelayed(this, FRAME_INTERVAL_MS);
        }
    };

    private void drawFrame() {
        back.eraseColor(Color.WHITE);
        int save = backCanvas.save();
        backCanvas.scale(drawScale, drawScale);
        // View.draw() はスクロール位置を引かないので、ここで合わせる。
        backCanvas.translate(-webView.getScrollX(), -webView.getScrollY());
        webView.capturing = true;
        try {
            webView.draw(backCanvas);
        } finally {
            webView.capturing = false;
            backCanvas.restoreToCount(save);
        }

        synchronized (frameLock) {
            Bitmap swap = front;
            front = back;
            back = swap;
            frontDirty = true;
        }
        backCanvas.setBitmap(back);
    }

    // ------------------------------------------------------------------
    // Unity から呼ぶ
    // ------------------------------------------------------------------

    /** 画素の受け渡し用バッファ(RGBA、上の行が先頭)。 */
    public ByteBuffer getPixelBuffer() {
        return pixels;
    }

    /** 新しいフレームがあればバッファにコピーして true を返す。 */
    public boolean consumeFrame() {
        synchronized (frameLock) {
            if (!frontDirty || front == null)
                return false;
            pixels.rewind();
            front.copyPixelsToBuffer(pixels);
            frontDirty = false;
            return true;
        }
    }

    public String getUrl() { return url; }
    public String getTitle() { return title; }
    public int getProgress() { return progress; }
    public boolean canGoBack() { return canGoBack; }
    public boolean canGoForward() { return canGoForward; }

    public void loadUrl(final String target) {
        ui.post(new Runnable() {
            @Override
            public void run() {
                if (webView != null)
                    webView.loadUrl(target);
            }
        });
    }

    /**
     * 手元で作った HTML(Web 検索の結果ページ)を表示する。HTTP の読み込みを許さずに済むよう、
     * ゲートウェイから WebSocket で受け取った HTML をそのまま渡す。
     * @param baseUrl 履歴と相対リンクの基準にする URL(戻るでこのページに戻れる)
     */
    public void loadHtml(final String html, final String baseUrl) {
        ui.post(new Runnable() {
            @Override
            public void run() {
                if (webView != null)
                    webView.loadDataWithBaseURL(baseUrl, html, "text/html", "utf-8", baseUrl);
            }
        });
    }

    public void goBack() {
        ui.post(new Runnable() {
            @Override
            public void run() {
                if (webView != null && webView.canGoBack())
                    webView.goBack();
            }
        });
    }

    public void goForward() {
        ui.post(new Runnable() {
            @Override
            public void run() {
                if (webView != null && webView.canGoForward())
                    webView.goForward();
            }
        });
    }

    public void reload() {
        ui.post(new Runnable() {
            @Override
            public void run() {
                if (webView != null)
                    webView.reload();
            }
        });
    }

    /**
     * @param action MotionEvent.ACTION_DOWN(0) / ACTION_UP(1) / ACTION_MOVE(2) / ACTION_CANCEL(3)
     * @param x      テクスチャ上の x [px](左が 0)
     * @param y      テクスチャ上の y [px](上が 0)
     */
    public void touch(final int action, final float x, final float y) {
        final long eventTime = SystemClock.uptimeMillis();
        ui.post(new Runnable() {
            @Override
            public void run() {
                if (webView == null)
                    return;
                if (action == MotionEvent.ACTION_DOWN)
                    downTime = eventTime;
                MotionEvent event = MotionEvent.obtain(downTime, eventTime, action, x / drawScale, y / drawScale, 0);
                event.setSource(InputDevice.SOURCE_TOUCHSCREEN);
                webView.dispatchTouchEvent(event);
                event.recycle();
            }
        });
    }

    /** フォーカス中の入力欄に文字を入力する。 */
    public void sendText(final String text) {
        ui.post(new Runnable() {
            @Override
            public void run() {
                if (webView == null || text == null || text.isEmpty())
                    return;
                KeyCharacterMap map = KeyCharacterMap.load(KeyCharacterMap.VIRTUAL_KEYBOARD);
                KeyEvent[] events = map.getEvents(text.toCharArray());
                if (events != null) {
                    for (KeyEvent event : events)
                        webView.dispatchKeyEvent(event);
                } else {
                    // キーに対応しない文字(日本語など)は JavaScript で挿入する。
                    webView.evaluateJavascript("document.execCommand('insertText', false, " + JSONObject.quote(text) + ")", null);
                }
            }
        });
    }

    /**
     * 文章を入れる。ページ内の入力欄が選ばれていればそこへ入力し、選ばれていなければ searchUrl + 文章 を開く。
     */
    public void inputText(final String text, final String searchUrl) {
        ui.post(new Runnable() {
            @Override
            public void run() {
                if (webView == null || text == null || text.isEmpty())
                    return;
                String script = "(function(t){var e=document.activeElement;"
                        + "var ok=e&&(e.isContentEditable||e.tagName==='TEXTAREA'||(e.tagName==='INPUT'&&"
                        + "!/^(button|submit|checkbox|radio|file|image|reset|range|color|hidden)$/i.test(e.type)));"
                        + "if(!ok)return false;document.execCommand('insertText',false,t);return true;})("
                        + JSONObject.quote(text) + ")";
                webView.evaluateJavascript(script, new ValueCallback<String>() {
                    @Override
                    public void onReceiveValue(String value) {
                        boolean inserted = "true".equals(value);
                        Log.i(TAG, "文章入力: " + (inserted ? "入力欄へ" : "検索へ"));
                        if (inserted || webView == null || searchUrl == null || searchUrl.isEmpty())
                            return;
                        try {
                            webView.loadUrl(searchUrl + URLEncoder.encode(text, "UTF-8"));
                        } catch (Exception e) {
                            Log.e(TAG, "検索 URL を作れませんでした", e);
                        }
                    }
                });
            }
        });
    }

    /** KeyEvent.KEYCODE_* を 1 回押して離す(Enter = 66, Backspace = 67)。 */
    public void sendKey(final int keyCode) {
        ui.post(new Runnable() {
            @Override
            public void run() {
                if (webView == null)
                    return;
                long now = SystemClock.uptimeMillis();
                webView.dispatchKeyEvent(new KeyEvent(now, now, KeyEvent.ACTION_DOWN, keyCode, 0));
                webView.dispatchKeyEvent(new KeyEvent(now, now, KeyEvent.ACTION_UP, keyCode, 0));
            }
        });
    }

    public void destroy() {
        ui.post(new Runnable() {
            @Override
            public void run() {
                destroyed = true;
                ui.removeCallbacks(frameTick);
                if (webView != null) {
                    ViewGroup parent = (ViewGroup) webView.getParent();
                    if (parent != null)
                        parent.removeView(webView);
                    webView.destroy();
                    webView = null;
                }
            }
        });
    }

    /**
     * ウィンドウへの通常描画は捨て(誰にも見えないので無駄)、再描画の要求だけを拾う WebView。
     * フィールドに初期化子を付けないこと: 親クラスのコンストラクタ内から invalidate() が呼ばれる。
     */
    private static class CaptureWebView extends WebView {
        volatile boolean dirty;
        boolean capturing;

        CaptureWebView(Context context) {
            super(context);
        }

        @Override
        protected void onDraw(Canvas canvas) {
            if (capturing)
                super.onDraw(canvas);
            else
                dirty = true;
        }

        @Override
        public void invalidate() {
            super.invalidate();
            dirty = true;
        }

        @Override
        public void invalidate(Rect rect) {
            super.invalidate(rect);
            dirty = true;
        }

        @Override
        public void invalidate(int l, int t, int r, int b) {
            super.invalidate(l, t, r, b);
            dirty = true;
        }

        // システムのソフトキーボードは出さない(文字は Unity 側のキーボードから sendText で入れる)。
        @Override
        public boolean onCheckIsTextEditor() {
            return false;
        }

        @Override
        public InputConnection onCreateInputConnection(EditorInfo outAttrs) {
            return null;
        }
    }
}
