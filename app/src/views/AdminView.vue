<script setup lang="ts">
import { ref, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { useQuasar, type QForm } from 'quasar'
import apiClient from '@/api/client'
import { useAuthStore } from '@/stores/auth'

interface PageItem {
  slug: string
  title: string
  contentType: string
  isPublished: boolean
  showInNav: boolean
  navTitle: string
}

const pages = ref<PageItem[]>([])
const loading = ref(false)
const authStore = useAuthStore()
const router = useRouter()
const $q = useQuasar()

const confirmDelete = ref(false)
const deleteSlug = ref('')
const deleteTitle = ref('')
const deleting = ref(false)

const showChangePassword = ref(false)
const changingPassword = ref(false)
const passwordFormRef = ref<QForm | null>(null)
const currentPassword = ref('')
const newPassword = ref('')
const confirmNewPassword = ref('')
const showCurrentPassword = ref(false)
const showNewPassword = ref(false)
const showConfirmPassword = ref(false)

onMounted(async () => {
  loading.value = true
  try {
    const response = await apiClient.get('/pages')
    pages.value = response.data
  } catch (error) {
    console.error('Failed to load pages', error)
  } finally {
    loading.value = false
  }
})

function editPage(slug: string) {
  router.push(`/admin/pages/${slug}/edit`)
}

function createPage() {
  router.push('/admin/pages/create')
}

function promptDelete(slug: string, title: string) {
  deleteSlug.value = slug
  deleteTitle.value = title
  confirmDelete.value = true
}

async function doDelete() {
  deleting.value = true
  try {
    await apiClient.delete(`/pages/${deleteSlug.value}`)
    pages.value = pages.value.filter(p => p.slug !== deleteSlug.value)
    confirmDelete.value = false
  } catch (error) {
    console.error('Failed to delete page', error)
  } finally {
    deleting.value = false
  }
}

function logout() {
  authStore.logout()
  router.push('/')
}

const requiredRule = (val: string) => (val && val.length > 0) || 'Required'
const newPasswordRules = [
  requiredRule,
  (val: string) => val.length >= 8 || 'Must be at least 8 characters',
  (val: string) => val !== currentPassword.value || 'Must differ from the current password'
]
const confirmPasswordRules = [
  requiredRule,
  (val: string) => val === newPassword.value || 'Passwords do not match'
]

function openChangePassword() {
  currentPassword.value = ''
  newPassword.value = ''
  confirmNewPassword.value = ''
  showCurrentPassword.value = false
  showNewPassword.value = false
  showConfirmPassword.value = false
  passwordFormRef.value?.resetValidation()
  showChangePassword.value = true
}

async function submitChangePassword() {
  const valid = await passwordFormRef.value?.validate()
  if (!valid) return

  changingPassword.value = true
  try {
    await apiClient.post('/auth/change-password', {
      currentPassword: currentPassword.value,
      newPassword: newPassword.value,
      confirmNewPassword: confirmNewPassword.value
    })
    showChangePassword.value = false
    $q.notify({ type: 'positive', message: 'Password changed successfully' })
  } catch (err: any) {
    let message = 'Failed to change password. Please try again.'
    if (err.response?.data?.errors) {
      message = Object.values(err.response.data.errors).flat().join(', ')
    } else if (err.response?.data?.message) {
      message = err.response.data.message
    }
    $q.notify({ type: 'negative', message })
    console.error('Failed to change password', err)
  } finally {
    changingPassword.value = false
  }
}
</script>

<template>
  <q-page padding>
    <q-card>
      <q-card-section class="row items-center justify-between">
        <div class="text-h5">Admin Dashboard</div>
        <div class="q-gutter-sm">
          <q-btn label="Change Password" color="primary" flat @click="openChangePassword" />
          <q-btn label="Logout" color="negative" flat @click="logout" />
        </div>
      </q-card-section>
      <q-separator />
      <q-card-section>
        <div class="row q-gutter-md">
          <q-btn label="Manage Pages" color="primary" @click="router.push('/admin')" />
          <q-btn label="Manage Sermons" color="primary" @click="router.push('/admin/podcast')" />
        </div>
      </q-card-section>
    </q-card>

    <q-card class="q-mt-md">
      <q-card-section class="row items-center justify-between">
        <div class="text-h6">Pages</div>
        <q-btn label="Create New Page" color="positive" size="sm" @click="createPage" />
      </q-card-section>
      <q-separator />
      <q-card-section>
        <q-table
          :rows="pages"
          :columns="[
            { name: 'title', label: 'Title', field: 'title', align: 'left' },
            { name: 'slug', label: 'Slug', field: 'slug', align: 'left' },
            { name: 'format', label: 'Format', field: 'contentType', align: 'left' },
            { name: 'published', label: 'Published', field: 'isPublished', align: 'center' },
            { name: 'nav', label: 'In Nav', field: 'showInNav', align: 'center' },
            { name: 'navTitle', label: 'Nav Text', field: 'navTitle', align: 'left' },
            { name: 'actions', label: 'Actions', field: 'actions', align: 'center' }
          ]"
          row-key="slug"
          :loading="loading"
          flat
          bordered
        >
          <template v-slot:body-cell-format="props">
            <q-td :props="props">
              <q-chip
                :color="props.row.contentType === 'markdown' ? 'secondary' : props.row.contentType === 'html' ? 'accent' : 'primary'"
                text-color="white"
                dense
              >
                {{ props.row.contentType === 'markdown' ? 'Markdown' : props.row.contentType === 'html' ? 'HTML' : 'WYSIWYG' }}
              </q-chip>
            </q-td>
          </template>
          <template v-slot:body-cell-published="props">
            <q-td :props="props">
              <q-icon
                :name="props.row.isPublished ? 'check_circle' : 'cancel'"
                :color="props.row.isPublished ? 'positive' : 'grey'"
                size="sm"
              />
            </q-td>
          </template>
          <template v-slot:body-cell-nav="props">
            <q-td :props="props">
              <q-icon
                :name="props.row.showInNav ? 'check_circle' : 'cancel'"
                :color="props.row.showInNav ? 'positive' : 'grey'"
                size="sm"
              />
            </q-td>
          </template>
          <template v-slot:body-cell-actions="props">
            <q-td :props="props">
              <div class="q-gutter-xs">
                <q-btn
                  label="Edit"
                  color="primary"
                  size="sm"
                  @click="editPage(props.row.slug)"
                />
                <q-btn
                  label="Delete"
                  color="negative"
                  size="sm"
                  flat
                  @click="promptDelete(props.row.slug, props.row.title)"
                />
              </div>
            </q-td>
          </template>
        </q-table>
      </q-card-section>
    </q-card>

    <q-dialog v-model="showChangePassword" persistent>
      <q-card style="min-width: 360px">
        <q-card-section class="row items-center justify-between">
          <div class="text-h6" id="change-password-title">Change Password</div>
          <q-btn icon="close" flat round dense aria-label="Close" v-close-popup />
        </q-card-section>
        <q-separator />
        <q-card-section>
          <q-form ref="passwordFormRef" @submit.prevent="submitChangePassword">
            <q-input
              v-model="currentPassword"
              :type="showCurrentPassword ? 'text' : 'password'"
              label="Current Password"
              outlined
              dense
              autocomplete="current-password"
              :rules="[requiredRule]"
              class="q-mb-md"
            >
              <template v-slot:append>
                <q-icon
                  :name="showCurrentPassword ? 'visibility' : 'visibility_off'"
                  class="cursor-pointer"
                  :aria-label="showCurrentPassword ? 'Hide password' : 'Show password'"
                  role="button"
                  tabindex="0"
                  @click="showCurrentPassword = !showCurrentPassword"
                  @keyup.enter="showCurrentPassword = !showCurrentPassword"
                  @keyup.space="showCurrentPassword = !showCurrentPassword"
                />
              </template>
            </q-input>
            <q-input
              v-model="newPassword"
              :type="showNewPassword ? 'text' : 'password'"
              label="New Password"
              outlined
              dense
              autocomplete="new-password"
              :rules="newPasswordRules"
              hint="At least 8 characters"
              class="q-mb-md"
            >
              <template v-slot:append>
                <q-icon
                  :name="showNewPassword ? 'visibility' : 'visibility_off'"
                  class="cursor-pointer"
                  :aria-label="showNewPassword ? 'Hide password' : 'Show password'"
                  role="button"
                  tabindex="0"
                  @click="showNewPassword = !showNewPassword"
                  @keyup.enter="showNewPassword = !showNewPassword"
                  @keyup.space="showNewPassword = !showNewPassword"
                />
              </template>
            </q-input>
            <q-input
              v-model="confirmNewPassword"
              :type="showConfirmPassword ? 'text' : 'password'"
              label="Confirm New Password"
              outlined
              dense
              autocomplete="new-password"
              :rules="confirmPasswordRules"
              class="q-mb-sm"
            >
              <template v-slot:append>
                <q-icon
                  :name="showConfirmPassword ? 'visibility' : 'visibility_off'"
                  class="cursor-pointer"
                  :aria-label="showConfirmPassword ? 'Hide password' : 'Show password'"
                  role="button"
                  tabindex="0"
                  @click="showConfirmPassword = !showConfirmPassword"
                  @keyup.enter="showConfirmPassword = !showConfirmPassword"
                  @keyup.space="showConfirmPassword = !showConfirmPassword"
                />
              </template>
            </q-input>
            <q-card-actions align="right" class="q-px-none q-pt-sm">
              <q-btn flat label="Cancel" v-close-popup />
              <q-btn
                type="submit"
                label="Change Password"
                color="primary"
                :loading="changingPassword"
              />
            </q-card-actions>
          </q-form>
        </q-card-section>
      </q-card>
    </q-dialog>

    <q-dialog v-model="confirmDelete" persistent>
      <q-card>
        <q-card-section class="row items-center">
          <q-avatar icon="warning" color="negative" text-color="white" />
          <span class="q-ml-sm">Are you sure you want to delete "<strong>{{ deleteTitle }}</strong>"?</span>
        </q-card-section>
        <q-card-actions align="right">
          <q-btn flat label="Cancel" v-close-popup />
          <q-btn flat label="Delete" color="negative" :loading="deleting" @click="doDelete" />
        </q-card-actions>
      </q-card>
    </q-dialog>
  </q-page>
</template>
