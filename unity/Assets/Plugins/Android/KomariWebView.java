package com.komariar.web;

import android.app.Activity;
import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Rect;
import android.net.Uri;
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

import org.json.JSONArray;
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
    /** 該当箇所を探す回数と、読み込み後に遅れて出る本文を待つ間隔 [ms]。 */
    private static final long[] MARK_RETRY_MS = {1500, 3500};

    /**
     * ページの文章から、渡した文を空白を無視して探し、黄色の印を付けて、最初の印が画面の上から 2 割ほどに来るまでスクロールする。
     * 文が丸ごと見つからなければ先頭 24 字で探す。印は文の終わり(30 字まで)へ広げる。戻り値は "found" / "done" / "none"。
     * 引数の文は Web から来たものなので、JSON の文字列として埋め込む(コードとしては扱わない)。
     */
    private static final String MARK_SCRIPT = "(function(frags){"
            + "var A='data-inspire-mark';if(document.querySelector('mark['+A+']'))return 'done';"
            + "if(!document.body)return 'none';"
            + "var skip={SCRIPT:1,STYLE:1,NOSCRIPT:1,TEXTAREA:1,TEMPLATE:1};"
            + "var WS=/[\\s\\u200b]/,nodes=[],ni=[],oi=[],parts=[],"
            + "w=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT,null),n;"
            + "while((n=w.nextNode())){var p=n.parentElement;if(!p||skip[p.tagName])continue;"
            + "var s=n.nodeValue,k=nodes.length,kept=0;"
            + "for(var i=0;i<s.length;i++){var c=s.charCodeAt(i);"
            + "if(c<=32||(c>127&&WS.test(s[i])))continue;parts.push(s[i]);ni.push(k);oi.push(i);kept++;}"
            + "if(kept)nodes.push(n);}"
            + "var text=parts.join(''),ends='。．.!?！？';"
            + "function norm(t){return String(t).replace(/[\\s\\u200b]+/g,'');}"
            + "function extend(a,e){var lim=Math.min(text.length,e+30);"
            + "while(e<lim&&ends.indexOf(text[e-1])<0)e++;return [a,e];}"
            + "function find(f){if(f.length<6)return null;var i=text.indexOf(f);if(i>=0)return extend(i,i+f.length);"
            + "if(f.length>24){i=text.indexOf(f.slice(0,24));if(i>=0)return extend(i,i+24);}return null;}"
            + "var found=[];for(var x=0;x<frags.length;x++){var r=find(norm(frags[x]));if(r)found.push(r);}"
            + "if(!found.length)return 'none';"
            + "found.sort(function(p,q){return p[0]-q[0];});"
            + "var spans=[];for(var y=0;y<found.length;y++){var last=spans[spans.length-1];"
            + "if(last&&found[y][0]<last[1]){last[1]=Math.max(last[1],found[y][1]);}else spans.push(found[y]);}"
            + "function wrap(a,b){var first=null,ka=ni[a],kb=ni[b-1];"
            + "for(var j=kb;j>=ka;j--){var node=nodes[j],from=j===ka?oi[a]:0,to=j===kb?oi[b-1]+1:node.nodeValue.length;"
            + "if(to<=from)continue;try{var g=document.createRange();g.setStart(node,from);g.setEnd(node,to);"
            + "var m=document.createElement('mark');m.setAttribute(A,'');"
            + "m.style.cssText='background:#ffe45c!important;color:#111!important;border-radius:3px;box-shadow:0 0 0 2px #ffe45c';"
            + "g.surroundContents(m);first=m;}catch(e){}}return first;}"
            + "var marks=[];for(var z=spans.length-1;z>=0;z--){var m=wrap(spans[z][0],spans[z][1]);if(m)marks.unshift(m);}"
            + "for(var v=0;v<marks.length;v++){if(marks[v].getClientRects().length){"
            + "marks[v].scrollIntoView({block:'start'});window.scrollBy(0,-Math.round(innerHeight*0.2));return 'found';}}"
            + "return marks.length?'found':'none';})(";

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
    // 開いたページで探す文(JSON の配列)。見つかるか、あきらめたら null にする。
    private String markFragments;
    private String markSite;
    private int markTries;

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
                // 印を付けるページから人がリンクで別のページへ移ったら、印付けはやめる
                // (同意画面など別のサイトで押したときは、元のページに戻るので続ける)。
                if (request.hasGesture() && request.isForMainFrame() && sameSite(siteOf(view.getUrl()), markSite))
                    markFragments = null;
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
                if (markFragments != null && markTries == 0)
                    tryMark(markFragments, pageUrl);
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

    private static String siteOf(String pageUrl) {
        String host = pageUrl != null ? Uri.parse(pageUrl).getHost() : null;
        if (host == null)
            return "";
        host = host.toLowerCase();
        if (host.startsWith("www."))
            host = host.substring(4);
        else if (host.startsWith("m."))
            host = host.substring(2);
        return host;
    }

    /** 同じサイトか(サブドメインの違いは同じとみなす)。 */
    private static boolean sameSite(String site, String target) {
        if (site.isEmpty() || target == null || target.isEmpty())
            return false;
        return site.equals(target) || site.endsWith("." + target) || target.endsWith("." + site);
    }

    /** UI スレッドで呼ぶ。開いたページで文を探し、見つからなければ間を置いて探し直す。 */
    private void tryMark(final String fragments, String pageUrl) {
        if (webView == null || !fragments.equals(markFragments))
            return;
        // 同意画面など別のサイトへ転送された間は探さない。元のサイトに戻ってきた onPageFinished で、
        // 最初から探し直せるように回数を戻しておく。
        if (!sameSite(siteOf(pageUrl), markSite)) {
            markTries = 0;
            return;
        }
        markTries++;
        webView.evaluateJavascript(MARK_SCRIPT + fragments + ")", new ValueCallback<String>() {
            @Override
            public void onReceiveValue(String value) {
                if (!fragments.equals(markFragments))
                    return;
                boolean found = "\"found\"".equals(value) || "\"done\"".equals(value);
                if (found || markTries > MARK_RETRY_MS.length) {
                    Log.i(TAG, "該当箇所の印: " + (found ? "付けた" : "見つからない"));
                    markFragments = null;
                    return;
                }
                ui.postDelayed(new Runnable() {
                    @Override
                    public void run() {
                        if (webView != null)
                            tryMark(fragments, webView.getUrl());
                    }
                }, MARK_RETRY_MS[markTries - 1]);
            }
        });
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
                markFragments = null;
                if (webView != null)
                    webView.loadUrl(target);
            }
        });
    }

    /**
     * ページを開き、読み込みが終わったら文(改行区切り)を探して印を付け、そこまでスクロールする(Web 検索の出典)。
     */
    public void loadUrlAndMark(final String target, final String fragmentLines) {
        final JSONArray fragments = new JSONArray();
        for (String line : fragmentLines != null ? fragmentLines.split("\n") : new String[0]) {
            if (!line.trim().isEmpty())
                fragments.put(line);
        }
        ui.post(new Runnable() {
            @Override
            public void run() {
                if (webView == null)
                    return;
                markFragments = fragments.length() > 0 ? fragments.toString() : null;
                markSite = siteOf(target);
                markTries = 0;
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
                markFragments = null;
                if (webView != null)
                    webView.loadDataWithBaseURL(baseUrl, html, "text/html", "utf-8", baseUrl);
            }
        });
    }

    public void goBack() {
        ui.post(new Runnable() {
            @Override
            public void run() {
                markFragments = null;
                if (webView != null && webView.canGoBack())
                    webView.goBack();
            }
        });
    }

    public void goForward() {
        ui.post(new Runnable() {
            @Override
            public void run() {
                markFragments = null;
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
