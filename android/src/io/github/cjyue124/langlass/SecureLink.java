package io.github.cjyue124.langlass;

import android.content.Context;
import android.content.SharedPreferences;
import org.java_websocket.client.WebSocketClient;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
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
    // For first contact only. The one public metadata request carries no
    // pairing data. All session sockets below still require the confirmed pin.
    private static final class Probe implements X509TrustManager {
        final String ip;
        X509Certificate leaf;
        Probe(String ip){this.ip=ip;}
        public X509Certificate[] getAcceptedIssuers(){return new X509Certificate[0];}
        public void checkClientTrusted(X509Certificate[] chain,String type) throws CertificateException {
            throw new CertificateException("Client certificates not accepted");
        }
        public void checkServerTrusted(X509Certificate[] chain,String type) throws CertificateException {
            if (chain==null || chain.length==0) throw new CertificateException("No leaf");
            X509Certificate cert=chain[0];
            cert.checkValidity();
            try {cert.verify(cert.getPublicKey());}
            catch(java.security.GeneralSecurityException e){throw new CertificateException(e);}
            if(cert.getSubjectAlternativeNames()!=null)
                for(List<?> name:cert.getSubjectAlternativeNames())
                    if(Integer.valueOf(7).equals(name.get(0)) && ip.equals(name.get(1))) {
                        leaf=cert;
                        return;
                    }
            throw new CertificateException("Certificate for another address");
        }
    }

    private static SSLSocket handshake(String host,Probe probe,Socket net,int timeout) throws Exception {
        int port=Integer.parseInt(host.split(":")[1]);
        SSLContext tls=SSLContext.getInstance("TLS");
        tls.init(null,new TrustManager[]{probe},null);
        net.connect(new InetSocketAddress(probe.ip,port),timeout);
        net.setSoTimeout(timeout);
        SSLSocket s=(SSLSocket)tls.getSocketFactory().createSocket(net,probe.ip,port,true);
        s.setSoTimeout(timeout);
        s.setEnabledProtocols(java.util.Arrays.asList(s.getSupportedProtocols()).contains("TLSv1.3") ?
            new String[]{"TLSv1.3","TLSv1.2"} : new String[]{"TLSv1.2"});
        s.startHandshake();
        if(probe.leaf==null)throw new IOException("No server certificate");
        return s;
    }

    static X509Certificate inspect(String host) throws Exception {
        Probe probe=new Probe(host.split(":")[0]);
        try(Socket net=new Socket(); SSLSocket s=handshake(host,probe,net,4500)) {
            return probe.leaf;
        }
    }

    static PhoneSettings.Computer describe(Context context,String host,Socket net) throws Exception {
        Probe probe=new Probe(host.split(":")[0]);
        try(SSLSocket s=handshake(host,probe,net,1250)) {
            String request="GET /device HTTP/1.1\r\nHost: "+host+"\r\nConnection: close\r\n\r\n";
            s.getOutputStream().write(request.getBytes(StandardCharsets.US_ASCII));
            byte[] data=new byte[1024];
            int used=0,total=-1;
            long limit=android.os.SystemClock.elapsedRealtime()+1500;
            while(used<data.length && used!=total && android.os.SystemClock.elapsedRealtime()<limit) {
                int n=s.getInputStream().read(data,used,data.length-used);
                if(n<0)break;
                used+=n;
                if(total<0) {
                    String header=new String(data,0,used,StandardCharsets.US_ASCII);
                    int end=header.indexOf("\r\n\r\n");
                    if(end<0)continue;
                    for(String field:header.substring(0,end).split("\r\n"))if(field.startsWith("Content-Length: ")) {
                        int body=Integer.parseInt(field.substring(16));
                        if(body<=0 || body>256)return null;
                        total=end+4+body;
                    }
                    if(total<0)return null;
                }
            }
            if(total!=used)return null;
            String response=new String(data,0,used,StandardCharsets.UTF_8);
            int i=response.indexOf("\r\n\r\n");
            if(i<0 || !response.startsWith("HTTP/1.1 200 OK\r\n") || used==data.length)return null;
            String[] parts=response.substring(i+4).split("\n",-1);
            if(parts.length!=4 || !parts[0].equals("LanGlass/1") ||
                !(parts[1].equals("ready") || parts[1].equals("busy")) ||
                !(parts[2].equals("control") || parts[2].equals("view")) ||
                !PhoneSettings.valid(parts[3]))return null;
            String pinned=peers(context).getString(host,null);
            boolean changed=pinned!=null && !pinned.equals(fingerprint(probe.leaf));
            return new PhoneSettings.Computer(host,parts[3],parts[1].equals("busy"),parts[2].equals("control"),changed);
        }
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
        socket.addHeader("X-LanGlass-Device",android.util.Base64.encodeToString(
            new PhoneSettings(context).name().getBytes(StandardCharsets.UTF_8),android.util.Base64.NO_WRAP));
    }
}
