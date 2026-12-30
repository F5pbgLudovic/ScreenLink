package fr.f5pbg.screenlink.pc;

import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.SocketTimeoutException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/** Cherche les PC où l'accès depuis le téléphone est activé (diffusion UDP sur le réseau local). Java pur. */
public final class Discovery {
    public static final class Found {
        public final String name, host;
        public final int port;
        public Found(String name, String host, int port) { this.name = name; this.host = host; this.port = port; }
    }

    public static List<Found> scan(int timeoutMs) {
        Map<String, Found> found = new LinkedHashMap<>();
        try (DatagramSocket s = new DatagramSocket()) {
            s.setBroadcast(true);
            s.setSoTimeout(200);
            byte[] q = "SLDISC1?".getBytes("US-ASCII");
            List<InetAddress> targets = new ArrayList<>();
            targets.add(InetAddress.getByName("255.255.255.255"));
            try {
                for (NetworkInterface ni : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                    if (!ni.isUp() || ni.isLoopback()) continue;
                    for (InterfaceAddress a : ni.getInterfaceAddresses())
                        if (a.getBroadcast() != null) targets.add(a.getBroadcast());
                }
            } catch (Exception e) { /* diffusion générale seulement */ }
            long start = System.currentTimeMillis(), end = start + timeoutMs;
            int sent = 0;
            byte[] buf = new byte[512];
            while (System.currentTimeMillis() < end) {
                // deux envois au cas où le premier se perd
                if (sent == 0 || (sent == 1 && System.currentTimeMillis() - start > timeoutMs / 3)) {
                    for (InetAddress t : targets) {
                        try { s.send(new DatagramPacket(q, q.length, t, PcClient.PORT)); } catch (Exception e) { /* carte sans diffusion */ }
                    }
                    sent++;
                }
                try {
                    DatagramPacket p = new DatagramPacket(buf, buf.length);
                    s.receive(p);
                    String r = new String(p.getData(), 0, p.getLength(), "UTF-8");
                    if (!r.startsWith("SLDISC1!")) continue;
                    String name = p.getAddress().getHostAddress();
                    int port = PcClient.PORT;
                    for (String line : r.split("\n")) {
                        if (line.startsWith("name=")) name = line.substring(5).trim();
                        else if (line.startsWith("port=")) port = Integer.parseInt(line.substring(5).trim());
                    }
                    found.put(p.getAddress().getHostAddress(), new Found(name, p.getAddress().getHostAddress(), port));
                } catch (SocketTimeoutException e) { /* on continue d'attendre */ }
            }
        } catch (Exception e) { /* pas de réseau */ }
        return new ArrayList<>(found.values());
    }
}
