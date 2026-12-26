package io.github.cjyue124.langlass;

import android.content.Context;
import android.content.SharedPreferences;
import org.java_websocket.client.WebSocketClient;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.security.MessageDigest;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.util.List;
import javax.net.ssl.*;

// No system trust changes. Learn the leaf before pairing and send the pairing
// code only to the exact certificate that was confirmed on the phone.
final class SecureLink {
    private static final class Probe implements X509TrustManager {
        X509Certificate leaf;
        public X509Certificate[] getAcceptedIssuers(){return new X509Certificate[0];}
        public void checkClientTrusted(X509Certificate[] chain,String type) throws CertificateException {
            throw new CertificateException("Client certificates not accepted");
        }
        public void checkServerTrusted(X509Certificate[] chain,String type) throws CertificateException {
            if (chain!=null && chain.length>0) leaf=chain[0];
            throw new CertificateException("Discovery only");
        }
    }

    static X509Certificate inspect(String host) throws Exception {
        String[] parts=host.split(":");
        int port=Integer.parseInt(parts[1]);
        Probe probe=new Probe();
        SSLContext tls=SSLContext.getInstance("TLS");
        tls.init(null,new TrustManager[]{probe},null);
        try(Socket net=new Socket()){
            net.connect(new InetSocketAddress(parts[0],port),4500);
            net.setSoTimeout(4500);
            try(SSLSocket s=(SSLSocket)tls.getSocketFactory().createSocket(net,parts[0],port,true)){
                try {s.startHandshake();}
                catch(SSLException expected) { if(probe.leaf==null) throw expected; }
            }
        }
        X509Certificate leaf=probe.leaf;
        if(leaf==null)throw new IOException("No server certificate");
        leaf.checkValidity();
        leaf.verify(leaf.getPublicKey());
        if(leaf.getSubjectAlternativeNames()!=null)
            for(List<?> name:leaf.getSubjectAlternativeNames())
                if(Integer.valueOf(7).equals(name.get(0)) && parts[0].equals(name.get(1)))return leaf;
        throw new CertificateException("Certificate for another address");
    }

    static String fingerprint(X509Certificate leaf) throws Exception {
        byte[] digest=MessageDigest.getInstance("SHA-256").digest(leaf.getEncoded());
        StringBuilder hex=new StringBuilder();
        for(byte b:digest)hex.append(String.format(java.util.Locale.ROOT,"%02X",b & 255));
        return hex.toString();
    }

    static SharedPreferences peers(Context context){
        return context.getSharedPreferences("paired_certificates",Context.MODE_PRIVATE);
    }

    static void configure(Context context,WebSocketClient socket,String host) throws Exception {
        String pin=peers(context).getString(host,null);
        if(pin==null)throw new CertificateException("Confirm the PC first");
        X509TrustManager trust=new X509TrustManager() {
            public X509Certificate[] getAcceptedIssuers(){return new X509Certificate[0];}
            public void checkClientTrusted(X509Certificate[] chain,String type) throws CertificateException {
                throw new CertificateException("Client certificates not accepted");
            }
            public void checkServerTrusted(X509Certificate[] chain,String type) throws CertificateException {
                if(chain==null || chain.length==0) throw new CertificateException("No certificate");
                chain[0].checkValidity();
                try {
                    if(!pin.equals(fingerprint(chain[0])))throw new CertificateException("Unconfirmed PC certificate");
                } catch(CertificateException e) {throw e;}
                catch(Exception e) {throw new CertificateException(e);}
            }
        };
        SSLContext tls=SSLContext.getInstance("TLS");
        tls.init(null,new TrustManager[]{trust},null);
        socket.setSocketFactory(tls.getSocketFactory());
        socket.setTcpNoDelay(true);
        socket.addHeader("Origin","https://"+host);
        socket.addHeader("User-Agent","Android LanGlass");
    }
}
