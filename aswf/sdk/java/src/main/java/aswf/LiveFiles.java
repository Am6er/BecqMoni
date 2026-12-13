package aswf;

import java.io.File;
import java.io.IOException;
import java.io.RandomAccessFile;
import java.nio.channels.FileChannel;
import java.nio.channels.FileLock;
import java.nio.file.Files;
import java.nio.file.StandardOpenOption;
import java.nio.file.attribute.BasicFileAttributes;
import java.util.ArrayDeque;
import java.util.HashMap;
import java.util.Map;

/**
 * POSIX record locks can disappear when ANY descriptor for an inode is
 * closed in the same process. Reuse idle SDK reader handles until the writer
 * releases its lock. No monitor is held while decoding or validating data.
 */
final class LiveFiles implements AutoCloseable {
    private static final Map<Object, LiveFiles> writers = new HashMap<>();
    private final ArrayDeque<RandomAccessFile> idle = new ArrayDeque<>();
    private final Object key;
    final FileChannel channel;
    private final FileLock lock;

    private static Object key(File file) throws IOException {
        if (File.separatorChar != '/') return file.getCanonicalPath();
        Object id = Files.readAttributes(file.toPath(), BasicFileAttributes.class).fileKey();
        return id != null ? id : file.getCanonicalPath();
    }

    private LiveFiles(Object key, FileChannel channel) throws IOException {
        this.key = key;
        this.channel = channel;
        lock = channel.tryLock(1L << 62, 1, false);
        if (lock == null) throw new IOException("live writer lock is held");
    }

    static synchronized LiveFiles open(File file, boolean create) throws IOException {
        Object id = create ? null : key(file);
        if (!create && writers.containsKey(id)) throw new IOException("live writer lock is held");
        FileChannel channel = create
            ? FileChannel.open(file.toPath(), StandardOpenOption.CREATE_NEW,
                               StandardOpenOption.WRITE, StandardOpenOption.READ)
            : FileChannel.open(file.toPath(), StandardOpenOption.WRITE, StandardOpenOption.READ);
        try {
            if (create) id = key(file);
            LiveFiles writer = new LiveFiles(id, channel);
            writers.put(id, writer);
            return writer;
        } catch (IOException | RuntimeException | Error failure) {
            try { channel.close(); } catch (IOException close) { failure.addSuppressed(close); }
            throw failure;
        }
    }

    static final class Input implements AutoCloseable {
        private final Object id;
        final RandomAccessFile file;
        private boolean closed;

        Input(String path) throws IOException {
            synchronized (LiveFiles.class) {
                id = File.separatorChar == '/' ? key(new File(path)) : null;
                LiveFiles writer = writers.get(id);
                if (writer == null || writer.idle.isEmpty()) file = new RandomAccessFile(path, "r");
                else {
                    file = writer.idle.removeFirst();
                    file.seek(0);
                }
            }
        }

        RandomAccessFile get() throws IOException {
            if (closed) throw new IOException("reader is closed");
            return file;
        }

        public void close() throws IOException {
            synchronized (LiveFiles.class) {
                if (closed) return;
                closed = true;
                LiveFiles writer = writers.get(id);
                if (writer == null) file.close();
                else writer.idle.addLast(file);
            }
        }
    }

    public void close() throws IOException {
        synchronized (LiveFiles.class) {
            if (writers.get(key) != this) return;
            writers.remove(key);
            IOException error = null;
            try { lock.release(); } catch (IOException e) { error = e; }
            try { channel.close(); } catch (IOException e) { error = e; }
            while (!idle.isEmpty()) {
                try { idle.removeFirst().close(); } catch (IOException e) { error = e; }
            }
            if (error != null) throw error;
        }
    }
}
