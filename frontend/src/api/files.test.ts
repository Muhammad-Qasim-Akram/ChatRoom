import { describe, expect, it } from 'vitest';
import { compressVideo } from './files';

describe('compressVideo', () => {
    it('returns original file unchanged for non-video input', async () => {
        const file = new File(['hello'], 'test.txt', { type: 'text/plain' });
        const result = await compressVideo(file);
        expect(result.changed).toBe(false);
        expect(result.file).toBe(file);
    });

    it('returns original file unchanged for oversized video', async () => {
        const bytes = new Uint8Array(301 * 1024 * 1024); // > 300 MB
        const file = new File([bytes], 'large.mp4', { type: 'video/mp4' });
        const result = await compressVideo(file);
        expect(result.changed).toBe(false);
        expect(result.file).toBe(file);
    });

    it('returns original file unchanged for video with no type', async () => {
        const file = new File(['hello'], 'test');
        const result = await compressVideo(file);
        expect(result.changed).toBe(false);
        expect(result.file).toBe(file);
    });
});
