package io.github.cjyue124.langlass;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.LinkAddress;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.RouteInfo;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import java.io.IOException;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;

// One short-lived round on a local network, only while the device page is open.
// No host enumeration, background service, tracking ID or pairing code.
final class ComputerFinder implements Runnable {
    private static final int PORT=47331;
    private final Context context;
    private final Handler main=new Handler(Looper.getMainLooper());
    private final Listener listener;
    private volatile boolean cancelled;
    private volatile DatagramSocket udp;
    private volatile Socket tls;

    interface Listener {
        void found(PhoneSettings.Computer computer);
        void done(boolean network);
    }

    ComputerFinder(Context c,Listener l) {
        context=c.getApplicationContext();
        listener=l;
    }

    void start(){new Thread(this,"LanGlass devices").start();}

    void cancel(){
        cancelled=true;
        DatagramSocket current=udp;
        if(current!=null)current.close();
        Socket pending=tls;
        if(pending!=null)try{pending.close();}catch(IOException ignored){}
    }

    private static boolean lan(ConnectivityManager manager,Network network) {
        NetworkCapabilities info=manager.getNetworkCapabilities(network);
        return info!=null && (info.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
            info.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET));
    }

    @Override public void run() {
        boolean ready=false;
        try {
            ConnectivityManager manager=context.getSystemService(ConnectivityManager.class);
            Network active=manager.getActiveNetwork();
            if(active==null || !lan(manager,active)) {
                active=null;
                for(Network n:manager.getAllNetworks())if(lan(manager,n)){active=n;break;}
            }
            if(active!=null && !cancelled) {
                LinkProperties links=manager.getLinkProperties(active);
                if(links!=null)ready=discover(active,links);
            }
        } catch(IOException | RuntimeException ignored) { }
        boolean ok=ready;
        main.post(()->{if(!cancelled)listener.done(ok);});
    }

    private boolean discover(Network network,LinkProperties links) throws IOException {
        Set<InetAddress> targets=new LinkedHashSet<>();
        String hostAlias=null;
        for(LinkAddress local:links.getLinkAddresses()) {
            if(!(local.getAddress() instanceof Inet4Address) || local.getAddress().isLoopbackAddress())continue;
            byte[] a=local.getAddress().getAddress();
            int prefix=local.getPrefixLength();
            if(prefix<1 || prefix>30)continue;
            for(int bit=prefix;bit<32;bit++)a[bit/8]|=(byte)(128>>(bit%8));
            targets.add(InetAddress.getByAddress(a));
            // Some access points suppress broadcasts. Ask only previously
            // selected LanGlass addresses on this link when history is enabled.
            for(PhoneSettings.Computer known:new PhoneSettings(context).history()) {
                if(!SecureLink.peers(context).contains(known.host))continue;
                InetAddress saved=InetAddress.getByName(known.host.split(":")[0]);
                if(saved.isLoopbackAddress() || !(saved instanceof Inet4Address))continue;
                byte[] bytes=saved.getAddress();
                for(int bit=prefix;bit<32;bit++)bytes[bit/8]|=(byte)(128>>(bit%8));
                if(Arrays.equals(bytes,a))targets.add(saved);
            }
            // Android's virtual Wi-Fi network maps this gateway to the host's
            // loopback interface. The reply advertises the real LAN endpoint.
            if(prefix==24 && "10.0.2.15".equals(local.getAddress().getHostAddress()))
                for(RouteInfo r:links.getRoutes())
                    if(r.isDefaultRoute() && r.getGateway()!=null && "10.0.2.2".equals(r.getGateway().getHostAddress())){
                        targets.add(r.getGateway());
                        hostAlias=r.getGateway().getHostAddress();
                    }
        }
        if(targets.isEmpty() || cancelled)return false;
        String id=UUID.randomUUID().toString().replace("-","").substring(0,24);
        byte[] question=("LanGlass/1 discover "+id).getBytes(StandardCharsets.US_ASCII);
        String prefix="LanGlass/1 here "+id+" ";
        Set<String> found=new LinkedHashSet<>();
        try(DatagramSocket client=new DatagramSocket()) {
            udp=client;
            network.bindSocket(client);
            client.setBroadcast(true);
            long start=SystemClock.elapsedRealtime();
            int sent=0;
            byte[] data=new byte[128];
            while(!cancelled && found.size()<12) {
                long elapsed=SystemClock.elapsedRealtime()-start;
                if(elapsed>=850)break;
                if(sent==0 || sent==1 && elapsed>=360) {
                    for(InetAddress target:targets) {
                        try {client.send(new DatagramPacket(question,question.length,target,PORT));}
                        catch(IOException ignored){}
                    }
                    sent++;
                }
                client.setSoTimeout(120);
                DatagramPacket packet=new DatagramPacket(data,data.length);
                try {client.receive(packet);} catch(SocketTimeoutException e){continue;}
                if(packet.getPort()!=PORT || packet.getLength()>=data.length)continue;
                String reply=new String(data,0,packet.getLength(),StandardCharsets.US_ASCII);
                if(!reply.startsWith(prefix))continue;
                String replyHost=reply.substring(prefix.length());
                String endpoint=MainActivity.endpoint(replyHost);
                if(endpoint==null || !endpoint.equals(replyHost) || endpoint.startsWith("127."))continue;
                String sender=packet.getAddress().getHostAddress();
                if(!endpoint.startsWith(sender+":") && !sender.equals(hostAlias))continue;
                if(found.add(endpoint))describe(network,endpoint);
            }
        } finally {udp=null;}
        return true;
    }

    private void describe(Network network,String endpoint) {
        if(cancelled)return;
        try(Socket socket=new Socket()) {
            tls=socket;
            network.bindSocket(socket);
            if(cancelled)return;
            PhoneSettings.Computer info=SecureLink.describe(context,endpoint,socket);
            if(info!=null)main.post(()->{if(!cancelled)listener.found(info);});
        } catch(Exception ignored) { /* Only advertise a live LanGlass TLS service. */ }
        finally {tls=null;}
    }
}
